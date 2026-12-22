using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace DocDesk
{
    // FileSystemWatcher events are hints. Re-read the affected source off the UI thread
    // so atomic saves, bulk renames and buffer overflows cannot leave half a folder indexed.
    internal sealed class FileMonitor : IDisposable
    {
        readonly Func<IEnumerable<Source>> discover;
        readonly Action<List<Entry>> publish;
        readonly Dictionary<string,FileSystemWatcher> watchers =
            new Dictionary<string,FileSystemWatcher>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string,List<Entry>> cache =
            new Dictionary<string,List<Entry>>(StringComparer.OrdinalIgnoreCase);
        readonly ConcurrentDictionary<string,bool> dirty =
            new ConcurrentDictionary<string,bool>(StringComparer.OrdinalIgnoreCase);
        readonly DispatcherTimer timer = new DispatcherTimer(DispatcherPriority.Background);
        bool busy, disposed;
        int revision;
        public bool Paused { get; set; }
        DateTime nextCheck=DateTime.MinValue;

        public FileMonitor(Func<IEnumerable<Source>> discover, Action<List<Entry>> publish)
        {
            this.discover=discover;
            this.publish=publish;
            timer.Interval=TimeSpan.FromMilliseconds(900);
            timer.Tick+=(s,e)=>Refresh();
        }
        public void Start() {timer.Start(); Refresh();}
        public void Rescan()
        {
            revision++;
            nextCheck=DateTime.MinValue;
            Refresh();
        }
        public void Dispose()
        {
            disposed=true;
            timer.Stop();
            foreach(var w in watchers.Values) w.Dispose();
            watchers.Clear();
        }
        void Watch(Source source)
        {
            if(watchers.ContainsKey(source.Root)) return;
            FileSystemWatcher w=null;
            try {
                w = new FileSystemWatcher(source.Root) {
                    IncludeSubdirectories=source.Recursive,
                    NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.LastWrite|NotifyFilters.Size,
                    InternalBufferSize=32768
                };
                void Signal(string relative, bool directoryPossible)
                {
                    if(string.IsNullOrEmpty(relative)) return;
                    var parts=relative.Split('\\');
                    for(int i=0;i<parts.Length-1;i++)
                        if(Catalog.SkipFolder(parts[i])) return;
                    var name=parts[parts.Length-1];
                    if(Catalog.Accept(name,source.Label) ||
                        (source.Recursive && directoryPossible && !Catalog.SkipFolder(name) &&
                         (!Path.HasExtension(name) || Directory.Exists(Path.Combine(source.Root,relative)))))
                        dirty.TryAdd(source.Root,false);
                }
                w.Created+=(s,e)=>Signal(e.Name,true);
                w.Deleted+=(s,e)=>Signal(e.Name,true);
                w.Renamed+=(s,e)=>{Signal(e.OldName,true); Signal(e.Name,true);};
                w.Changed+=(s,e)=>Signal(e.Name,false);
                w.Error+=(s,e)=>dirty[source.Root]=true;
                w.EnableRaisingEvents=true;
                watchers.Add(source.Root,w);
            }
            catch(Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                                      ex is ArgumentException || ex is System.ComponentModel.Win32Exception) {
                w?.Dispose();
            }
        }
        async void Refresh()
        {
            if(disposed || busy || Paused) return;
            int started=revision;
            var force=DateTime.UtcNow>=nextCheck;
            if(!force && dirty.IsEmpty) return;
            busy=true;
            try {
                var roots=discover().Where(r=>Directory.Exists(r.Root))
                    .GroupBy(r=>r.Root,StringComparer.OrdinalIgnoreCase).Select(g=>g.First()).ToList();
                foreach(var old in cache.Keys.Where(k=>!roots.Any(r=>string.Equals(k,r.Root,StringComparison.OrdinalIgnoreCase))).ToList()) {
                    cache.Remove(old);
                    if(watchers.TryGetValue(old,out var gone)) { gone.Dispose(); watchers.Remove(old); }
                }
                var rescan=new List<Source>();
                foreach(var root in roots) {
                    bool changed=dirty.TryRemove(root.Root,out var restart);
                    if(restart && watchers.TryGetValue(root.Root,out var stale)) {
                        stale.Dispose(); watchers.Remove(root.Root);
                    }
                    Watch(root);
                    if(force || changed || !cache.ContainsKey(root.Root)) rescan.Add(root);
                }
                foreach(var k in dirty.Keys.Where(k=>!watchers.ContainsKey(k)).ToList()) dirty.TryRemove(k,out _);
                var all=await Task.Run(()=>{
                    foreach(var r in rescan) cache[r.Root]=Catalog.Read(r);
                    var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    return cache.Values.SelectMany(v=>v).Where(f=>seen.Add(f.FullPath))
                        .OrderByDescending(f=>f.Updated).ThenBy(f=>f.FullPath,StringComparer.OrdinalIgnoreCase).ToList();
                });
                if(started!=revision || Paused) { nextCheck=DateTime.MinValue; return; }
                if(!disposed) publish(all);
                if(force) nextCheck=DateTime.UtcNow.AddMinutes(5);
            }
            finally { busy=false; }
        }
    }
}
