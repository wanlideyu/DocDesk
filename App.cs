using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace DocDesk
{
    public static class Program
    {
        [STAThread]
        public static void Main()
        {
            using(var show = new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\WenGaoTai.Show.v1",out var first))
            {
                if(!first) { show.Set(); return; }
                try {
                    var app = new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
                    var marks = new MarkStore(Path.Combine(Environment.GetFolderPath(
                        Environment.SpecialFolder.LocalApplicationData),"WenGaoTai","deliverable.txt"));
                    using(var desk = new Desk(Source.Discover,marks))
                    {
                        var registration=ThreadPool.RegisterWaitForSingleObject(show,(o,timeout)=>
                            app.Dispatcher.BeginInvoke(new Action(desk.Reveal)),null,-1,false);
                        try { app.Run(desk.Window); }
                        finally { registration.Unregister(null); }
                    }
                }
                catch(Exception ex) {
                    MessageBox.Show("启动或运行文稿台时遇到问题。\n"+ex.GetBaseException().Message,
                        "文稿台",MessageBoxButton.OK,MessageBoxImage.Warning);
                }
            }
        }
    }

    internal sealed partial class Desk : IDisposable
    {
        const int Id=0x2771;
        [DllImport("user32.dll",SetLastError=true)] static extern bool RegisterHotKey(IntPtr window,int id,uint mods,uint key);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr window,int id);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window,int attribute,ref int value,int size);
        public Window Window { get; }
        public bool Registered { get; private set; }
        readonly FileMonitor monitor;
        readonly MarkStore marks;
        readonly DataGrid grid;
        readonly TextBox search;
        string[] terms=Array.Empty<string>();
        readonly Forms.NotifyIcon tray;
        readonly System.Drawing.Icon icon;
        readonly Forms.ContextMenuStrip menu;
        HwndSource hook;
        IntPtr hwnd;
        bool exiting,filtered,loaded;
        List<Entry> files=new List<Entry>();
        T Get<T>(string id) where T:class => (T)Window.FindName(id);
        public Desk(Func<IEnumerable<Source>> discover, MarkStore marks)
        {
            this.marks=marks;
            var assembly=Assembly.GetExecutingAssembly();
            using(var xaml=assembly.GetManifestResourceStream("DocDesk.Window.xaml"))
                Window=(Window)XamlReader.Load(xaml);
            grid=Get<DataGrid>("List");
            search=Get<TextBox>("Search");
            monitor=new FileMonitor(discover,Publish);
            icon=System.Drawing.Icon.ExtractAssociatedIcon(assembly.Location);
            Window.Icon=Imaging.CreateBitmapSourceFromHIcon(icon.Handle,Int32Rect.Empty,
                System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            menu=new Forms.ContextMenuStrip();
            menu.Items.Add("打开文稿台",null,(s,e)=>Reveal());
            menu.Items.Add("退出",null,(s,e)=>Exit());
            tray=new Forms.NotifyIcon {Icon=icon,Text="文稿台 · Alt + Q",ContextMenuStrip=menu,Visible=true};
            tray.MouseClick+=(s,e)=>{ if(e.Button==Forms.MouseButtons.Left) Reveal(); };
            Window.SourceInitialized+=(s,e)=>{
                hwnd=new WindowInteropHelper(Window).Handle;
                if(Environment.OSVersion.Version.Build>=22000) {
                    int rounded=2; // DWMWCP_ROUND
                    DwmSetWindowAttribute(hwnd,33,ref rounded,sizeof(int));
                }
                hook=HwndSource.FromHwnd(hwnd);
                hook.AddHook(Messages);
                Register();
            };
            Window.Loaded+=(s,e)=>{if(!loaded) { loaded=true; monitor.Start(); }};
            Window.Closing+=(s,e)=>{
                if(!exiting && !Application.Current.Dispatcher.HasShutdownStarted) {
                    e.Cancel=true; Window.Hide();
                }
            };
            Application.Current.SessionEnding+=(s,e)=>exiting=true;
            Window.StateChanged+=(s,e)=>{
                bool max=Window.WindowState==WindowState.Maximized;
                Get<Border>("Frame").Margin=max ? new Thickness(SystemParameters.WindowResizeBorderThickness.Left+4) : new Thickness(0);
                Get<Button>("Max").Tag=max?"restore":"maximize";
                System.Windows.Automation.AutomationProperties.SetName(Get<Button>("Max"),max?"还原":"最大化");
                Get<Button>("Max").ToolTip=max?"还原":"最大化";
            };
            Get<Button>("Min").Click+=(s,e)=>Window.WindowState=WindowState.Minimized;
            Get<Button>("Max").Click+=(s,e)=>Window.WindowState=Window.WindowState==WindowState.Maximized ?
                WindowState.Normal : WindowState.Maximized;
            Get<Button>("Hide").Click+=(s,e)=>Window.Hide();
            Get<Button>("All").Click+=(s,e)=>ShowView(false);
            Get<Button>("Ready").Click+=(s,e)=>ShowView(true);
            var clear=Get<Button>("ClearSearch");
            clear.Click+=(s,e)=>{search.Clear(); search.Focus();};
            search.TextChanged+=(s,e)=>{
                CancelPendingEdit();
                clear.Visibility=search.Text.Length>0 ? Visibility.Visible : Visibility.Collapsed;
                terms=search.Text.Split((char[])null,StringSplitOptions.RemoveEmptyEntries);
                ShowView(filtered);
            };
            Window.PreviewKeyDown+=(s,e)=>{
                if(editor!=null) return;
                if(e.Key==Key.F && Keyboard.Modifiers==ModifierKeys.Control) {
                    CancelPendingEdit();
                    search.Focus();
                    search.SelectAll();
                    e.Handled=true;
                } else if(e.Key==Key.Escape && search.Text.Length>0) {
                    search.Clear();
                    e.Handled=true;
                }
            };
            grid.AddHandler(Button.ClickEvent,new RoutedEventHandler(Toggle));
            grid.MouseDoubleClick+=(s,e)=>{
                CancelPendingEdit();
                if(e.ChangedButton!=MouseButton.Left || Ancestor<Button>(e.OriginalSource)!=null ||
                   Ancestor<TextBox>(e.OriginalSource)!=null || Ancestor<Border>(e.OriginalSource)?.Tag as string=="editor") return;
                var entry=Ancestor<DataGridRow>(e.OriginalSource)?.Item as Entry;
                if(entry==null) return;
                try { Process.Start(new ProcessStartInfo(entry.FullPath){UseShellExecute=true}); }
                catch(Exception ex) when(ex is Win32Exception || ex is IOException || ex is InvalidOperationException) {
                    MessageBox.Show(Window,"无法打开此文件。\n"+ex.Message,"文稿台");
                }
            };
            grid.PreviewMouseLeftButtonDown+=StartDrag;
            grid.PreviewMouseMove+=Drag;
            SetupFileActions();
        }

        static T Ancestor<T>(object obj) where T:DependencyObject
        {
            var node=obj as DependencyObject;
            while(node!=null && !(node is T))
                node=node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
            return node as T;
        }
        Point dragStart;
        Entry dragItem;
        void StartDrag(object sender,MouseButtonEventArgs e)
        {
            dragItem=Ancestor<Button>(e.OriginalSource)==null && Ancestor<TextBox>(e.OriginalSource)==null && e.ClickCount==1 ?
                Ancestor<DataGridRow>(e.OriginalSource)?.Item as Entry : null;
            pressedLabel=dragItem==null ? null : Ancestor<TextBlock>(e.OriginalSource);
            dragStart=e.GetPosition(grid);
        }
        void Drag(object sender,MouseEventArgs e)
        {
            if(e.LeftButton!=MouseButtonState.Pressed) {dragItem=null; return;}
            if(dragItem==null) return;
            var delta=e.GetPosition(grid)-dragStart;
            if(Math.Abs(delta.X)<SystemParameters.MinimumHorizontalDragDistance &&
               Math.Abs(delta.Y)<SystemParameters.MinimumVerticalDragDistance) return;
            var file=dragItem.FullPath;
            dragItem=null;
            pressedLabel=null;
            if(!File.Exists(file)) return;
            try { DragDrop.DoDragDrop(grid,new DataObject(DataFormats.FileDrop,new[]{file}),DragDropEffects.Copy); }
            catch(COMException) { }
        }
        void Register()
        {
            if(Registered) return;
            Registered=RegisterHotKey(hwnd,Id,0x4001,0x51);
            Get<TextBlock>("Hotkey").Text=Registered?"Alt + Q    呼出 / 隐藏":"Alt + Q 被占用\n可点击托盘图标";
            tray.Text=Registered?"文稿台 · Alt + Q":"文稿台 · Alt + Q 被占用";
        }
        IntPtr Messages(IntPtr h,int msg,IntPtr w,IntPtr l,ref bool handled)
        {
            if(msg==0x312 && w.ToInt32()==Id) {
                handled=true;
                if(Window.IsVisible && Window.IsActive && Window.WindowState!=WindowState.Minimized) Window.Hide();
                else Reveal();
            }
            return IntPtr.Zero;
        }
        public void Reveal()
        {
            if(exiting) return;
            if(!Window.IsVisible) Window.Show();
            if(Window.WindowState==WindowState.Minimized) Window.WindowState=WindowState.Normal;
            Register();
            Window.Activate();
            SetForegroundWindow(hwnd);
        }
        void Publish(List<Entry> incoming)
        {
            if(grid.ItemsSource!=null && incoming.Count==files.Count && !incoming.Where((a,i)=>
                a.FullPath!=files[i].FullPath || a.Bytes!=files[i].Bytes || a.Updated!=files[i].Updated).Any()) return;
            foreach(var f in incoming) f.Ready=marks.Contains(f.FullPath);
            files=incoming;
            ShowView(filtered,true);
        }
        bool Matches(Entry f)
        {
            foreach(var term in terms)
                if(f.Name.IndexOf(term,StringComparison.OrdinalIgnoreCase)<0) return false;
            return true;
        }
        void ShowView(bool readyOnly,bool keepPosition=false)
        {
            var selected=keepPosition ? (grid.SelectedItem as Entry)?.FullPath : null;
            filtered=readyOnly;
            var ready=files.Where(f=>f.Ready).ToList();
            var display=filtered?ready:files;
            if(terms.Length>0) display=display.Where(Matches).ToList();
            Get<Button>("All").Tag=filtered?"":"selected";
            Get<Button>("Ready").Tag=filtered?"selected":"";
            Get<TextBlock>("TitleText").Text=filtered?"可交付":"全部文件";
            Get<TextBlock>("ReadyCount").Text=ready.Count.ToString();
            Get<TextBlock>("FileCount").Text=display.Count.ToString("N0")+(terms.Length>0 ? " 个结果" : " 个文件");
            var empty=Get<TextBlock>("Empty");
            empty.Text=terms.Length>0?"没有匹配的文件":filtered?"在文件右侧点「可交付」，就会显示在这里":"暂无文件";
            empty.Visibility=display.Count==0?Visibility.Visible:Visibility.Collapsed;
            grid.ItemsSource=display;
            if(selected!=null) grid.SelectedItem=display.FirstOrDefault(f=>f.FullPath==selected);
            if(!keepPosition && display.Count>0) grid.ScrollIntoView(display[0]);
        }
        void Toggle(object sender,RoutedEventArgs e)
        {
            if(!(e.OriginalSource is Button b) || !Equals(b.Tag,"mark") || !(b.DataContext is Entry f)) return;
            e.Handled=true;
            try { marks.Toggle(f); }
            catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException) {
                MessageBox.Show(Window,"未能保存标记。\n"+ex.Message,"文稿台"); return;
            }
            if(filtered) ShowView(true,true);
            else Get<TextBlock>("ReadyCount").Text=files.Count(a=>a.Ready).ToString();
        }
        public void Exit()
        {
            exiting=true;
            Application.Current.Shutdown();
        }
        public void Dispose()
        {
            CancelPendingEdit();
            feedbackTimer.Stop();
            monitor.Dispose();
            if(Registered) UnregisterHotKey(hwnd,Id);
            if(hook!=null && !hook.IsDisposed) hook.RemoveHook(Messages);
            tray.Visible=false;
            tray.Dispose(); menu.Dispose(); icon.Dispose();
        }
    }
}
