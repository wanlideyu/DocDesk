using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace DocDesk
{
    internal sealed class Source
    {
        public string Root { get; }
        public string Label { get; }
        public bool Recursive { get; }
        public Source(string root, string label, bool recursive)
        {
            Root = Path.GetFullPath(root).TrimEnd('\\');
            Label = label;
            Recursive = recursive;
        }

        public static IEnumerable<Source> Discover()
        {
            var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var downloads = Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders",
                "{374DE290-123F-4565-9164-39C4925E467B}", null) as string;
            yield return new Source(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "桌面", false);
            yield return new Source(downloads ?? Path.Combine(home,"Downloads"), "下载", false);
            yield return new Source(@"E:\BaiduNetdiskDownload", "下载", false);
            yield return new Source(Path.Combine(docs, "ChatGPT"), "ChatGPT", true);
            yield return new Source(Path.Combine(docs, "Codex"), "Codex", true);
            yield return new Source(@"D:\codex_project", "Codex", true);
            yield return new Source(@"D:\CodexFiles", "Codex", true);
            yield return new Source(@"E:\agent", "Codex", true);
            foreach (var baseName in new[] {"xwechat_files","WeChat Files"})
            {
                string[] accounts;
                try { accounts = Directory.GetDirectories(Path.Combine(docs,baseName)); }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }
                var suffix = baseName=="xwechat_files" ? @"msg\file" : @"FileStorage\File";
                foreach(var account in accounts)
                    yield return new Source(Path.Combine(account,suffix),"微信",true);
            }
        }
    }

    internal sealed class Entry : INotifyPropertyChanged
    {
        public string FullPath { get; private set; }
        public string Name { get; private set; }
        public string Extension => Path.GetExtension(Name);
        public void SetPath(string path)
        {
            FullPath=path;
            Name=Path.GetFileName(path);
            PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(nameof(FullPath)));
            PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(nameof(Name)));
        }
        public string SourceName { get; }
        public DateTime Updated { get; }
        public long Bytes { get; }
        public string Badge { get; }
        public string Color { get; }
        public string Size => Bytes < 1024 ? Bytes+" B" :
            Bytes < 1048576 ? Math.Ceiling(Bytes/1024d)+" KB" :
            Bytes < 1073741824 ? (Bytes/1048576d).ToString("0.#")+" MB" : (Bytes/1073741824d).ToString("0.#")+" GB";
        public string DateText => Updated.Date == DateTime.Today ? "今天 "+Updated.ToString("HH:mm") :
            Updated.Date == DateTime.Today.AddDays(-1) ? "昨天 "+Updated.ToString("HH:mm") :
            Updated.ToString(Updated.Year==DateTime.Today.Year ? "MM-dd HH:mm" : "yyyy-MM-dd");
        bool ready;
        public bool Ready {
            get => ready;
            set { if (ready==value) return; ready=value;
                PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(nameof(Ready))); }
        }
        public event PropertyChangedEventHandler PropertyChanged;
        public Entry(FileInfo file, string label)
        {
            FullPath=file.FullName;
            Name=file.Name;
            SourceName=label;
            Updated=file.CreationTime > file.LastWriteTime ? file.CreationTime : file.LastWriteTime;
            Bytes=file.Length;
            switch(file.Extension.ToLowerInvariant()) {
                case ".doc": case ".docx": case ".docm": case ".wps": case ".rtf": case ".odt":
                    Badge="W"; Color="#3372DA"; break;
                case ".xls": case ".xlsx": case ".xlsm": case ".csv": case ".et": case ".ods":
                    Badge="X"; Color="#19966C"; break;
                case ".ppt": case ".pptx": case ".pptm": case ".dps": case ".odp":
                    Badge="P"; Color="#E97937"; break;
                case ".pdf": Badge="PDF"; Color="#E45355"; break;
                case ".zip": case ".rar": case ".7z": case ".tar": case ".gz":
                    Badge="ZIP"; Color="#B48937"; break;
                case ".dwg": case ".dxf": case ".step": case ".stp": case ".prt":
                    Badge="CAD"; Color="#795CCE"; break;
                default: Badge=file.Extension.TrimStart('.').ToUpperInvariant(); Color="#65768C";
                    if (Badge.Length>3) Badge=Badge.Substring(0,3);
                    break;
            }
        }
    }

    internal sealed class MarkStore
    {
        readonly string path;
        readonly HashSet<string> paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public MarkStore(string file)
        {
            path=file;
            if(File.Exists(path)) paths.UnionWith(File.ReadAllLines(path,Encoding.UTF8));
        }
        public bool Contains(string p) => paths.Contains(p);
        public void Toggle(Entry entry)
        {
            var copy = new HashSet<string>(paths,StringComparer.OrdinalIgnoreCase);
            if(!copy.Remove(entry.FullPath)) copy.Add(entry.FullPath);
            Save(copy);
            entry.Ready=Contains(entry.FullPath);
        }
        void Save(HashSet<string> copy)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var temp=path+".tmp";
            File.WriteAllLines(temp,copy,Encoding.UTF8);
            if(File.Exists(path)) File.Replace(temp,path,null);
            else File.Move(temp,path);
            paths.Clear();
            paths.UnionWith(copy);
        }
        public void Rename(Entry entry,string input)
        {
            string stem=input.Trim();
            string old=entry.FullPath, ext=entry.Extension;
            if(stem==Path.GetFileNameWithoutExtension(old)) return;
            if(stem.EndsWith(ext,StringComparison.OrdinalIgnoreCase)) stem=stem.Substring(0,stem.Length-ext.Length).TrimEnd();
            if(stem.Length==0 || stem.EndsWith(".") || stem.IndexOfAny(Path.GetInvalidFileNameChars())>=0)
                throw new ArgumentException("文件名不能为空、以句点结尾或包含 Windows 禁用的字符。");
            if(System.Text.RegularExpressions.Regex.IsMatch(stem.Split('.')[0].TrimEnd(),
                @"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[1-9¹²³]|LPT[1-9¹²³])$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant))
                throw new ArgumentException("这是 Windows 保留名称，请换一个文件名。");
            var name=stem+ext;
            if(name.Length>255) throw new ArgumentException("文件名太长，请缩短后再试。");
            if(!Catalog.Accept(name,entry.SourceName))
                throw new ArgumentException("这个名称会被文稿台隐藏，请换一个名称。");
            string next=Path.Combine(Path.GetDirectoryName(old),name);
            if(old==next) return;
            if(!string.Equals(old,next,StringComparison.OrdinalIgnoreCase) && (File.Exists(next)||Directory.Exists(next)))
                throw new IOException("同一文件夹已有这个名称，请换一个文件名。");
            // Move within the same folder, without replacing an existing destination.
            File.Move(old,next);
            if(Contains(old)||Contains(next)) {
                var copy=new HashSet<string>(paths,StringComparer.OrdinalIgnoreCase);
                copy.Remove(next);
                copy.Remove(old);
                if(Contains(old)) copy.Add(next);
                try { Save(copy); }
                catch(Exception saveError) when(saveError is IOException || saveError is UnauthorizedAccessException) {
                    try { File.Move(next,old); }
                    catch(Exception undoError) when(undoError is IOException || undoError is UnauthorizedAccessException) {
                        entry.SetPath(next);
                        throw new IOException("文件已改名，但可交付标记保存失败。请重新检查标记。",saveError);
                    }
                    throw new IOException("无法保存可交付标记，已恢复原文件名。",saveError);
                }
            }
            entry.SetPath(next);
        }
    }

    internal static class Catalog
    {
        static readonly HashSet<string> extensions = new HashSet<string>(
            (".doc .docx .docm .wps .rtf .odt .pdf .xls .xlsx .xlsm .csv .et .ods .ppt .pptx .pptm .dps .odp "+
             ".txt .md .zip .rar .7z .tar .gz .dwg .dxf .step .stp .prt").Split(' '),
             StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> ignored = new HashSet<string>(
            "node_modules venv __pycache__ obj bin packages vendor cache tmp temp target".Split(' '),
            StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> projectNotes = new HashSet<string>(
            "README.md AGENTS.md CHANGELOG.md PROGRESS.md SKILL.md requirements.txt LICENSE.txt".Split(' '),
            StringComparer.OrdinalIgnoreCase);
        public static bool SkipFolder(string name) => name.StartsWith(".") || ignored.Contains(name);
        public static bool Accept(string name, string label)
        {
            if(string.IsNullOrEmpty(name) || name[0]=='.' || name[0]=='~') return false;
            return extensions.Contains(Path.GetExtension(name)) && !(label=="Codex" && projectNotes.Contains(name));
        }
        public static List<Entry> Read(Source source)
        {
            var files=new List<Entry>();
            var stack=new Stack<DirectoryInfo>();
            stack.Push(new DirectoryInfo(source.Root));
            const FileAttributes exclude=FileAttributes.Hidden|FileAttributes.System|FileAttributes.ReparsePoint;
            while(stack.Count>0)
            {
                var dir=stack.Pop();
                try {
                    foreach(var item in dir.EnumerateFileSystemInfos())
                    {
                        if((item.Attributes & exclude)!=0) continue;
                        if(item is DirectoryInfo child) {
                            if(source.Recursive && !SkipFolder(item.Name)) stack.Push(child);
                            continue;
                        }
                        if(!Accept(item.Name,source.Label)) continue;
                        try { files.Add(new Entry((FileInfo)item,source.Label)); }
                        catch(IOException) { }
                        catch(UnauthorizedAccessException) { }
                    }
                }
                catch(IOException) { }
                catch(UnauthorizedAccessException) { }
            }
            return files;
        }
    }
}
