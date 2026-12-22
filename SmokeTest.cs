using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DocDesk
{
    public static class SmokeTest
    {
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);
        static void Check(bool ok,string name) {
            if(!ok) throw new Exception("FAIL "+name);
            Console.WriteLine("OK "+name);
        }
        static Button MarkButton(DependencyObject item)
        {
            if(item is Button b && Equals(b.Tag,"mark")) return b;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(item);i++) {
                var found=MarkButton(VisualTreeHelper.GetChild(item,i));
                if(found!=null) return found;
            }
            return null;
        }
        static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
        static T Find<T>(DependencyObject item,Func<T,bool> match) where T:DependencyObject
        {
            if(item is T value && match(value)) return value;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(item);i++) {
                var found=Find(VisualTreeHelper.GetChild(item,i),match);
                if(found!=null) return found;
            }
            return null;
        }
        static void KeyPress(TextBox box,Key key)
        {
            box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(box),0,key)
                {RoutedEvent=Keyboard.PreviewKeyDownEvent});
        }
        static void ClickName(TextBlock label)
        {
            foreach (var type in new[]{Mouse.PreviewMouseDownEvent,Mouse.MouseDownEvent,
                                      Mouse.PreviewMouseUpEvent,Mouse.MouseUpEvent})
                label.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left)
                    { RoutedEvent=type });
        }
        static void RightClick(FrameworkElement target)
        {
            foreach (var type in new[]{Mouse.PreviewMouseDownEvent,Mouse.MouseDownEvent,
                                      Mouse.PreviewMouseUpEvent,Mouse.MouseUpEvent}) {
                var e=new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Right)
                    { RoutedEvent=type };
                target.RaiseEvent(e);
                if(type==Mouse.PreviewMouseUpEvent && e.Handled) return;
            }
            throw new Exception("right click not consumed");
        }
        static async Task TestActions(Desk desk,DataGrid list,Entry first,string mark)
        {
            var search=(TextBox)desk.Window.FindName("Search");
            var clear=(Button)desk.Window.FindName("ClearSearch");
            var total=list.Items.Count;
            search.Focus();
            search.Text="  测试   .PdF  ";
            Check(list.Items.Count==1 && ((Entry)list.Items[0]).Name=="测试.pdf",
                "case-insensitive multi-term filename and extension search");
            search.Text="测试";
            Check(list.Items.Count==2 && clear.IsVisible,"Chinese live search and clear button");
            Click((Button)desk.Window.FindName("Ready"));
            Check(list.Items.Count==0 && ((TextBlock)desk.Window.FindName("Empty")).IsVisible &&
                  ((TextBlock)desk.Window.FindName("ReadyCount")).Text=="1","search scoped to ready files, badges unaffected");
            search.Text="报告";
            Check(list.Items.Count==1 && list.Items[0]==first,"search within ready view");
            Click((Button)desk.Window.FindName("All"));
            Check(search.Text=="报告" && list.Items.Count==1,"keep terms on sidebar change");
            KeyPress(search,Key.Escape);
            Check(list.Items.Count==total && search.Text=="","Escape restores all");
            search.Text="DOCX";
            desk.Window.UpdateLayout();
            Capture(desk.Window,"search.png");
            Click(clear);
            Check(list.Items.Count==total && !clear.IsVisible,"clear icon restores list");
            desk.Window.UpdateLayout();
            var row=(DataGridRow)list.ItemContainerGenerator.ContainerFromIndex(0);
            var text=Find<TextBlock>(row,t=>Equals(t.Tag,"filename"));
            var editor=Find<TextBox>(row,t=>true);
            var initial=first.FullPath;
            var second=(Entry)list.Items[1];
            DataObject payload=null;
            int copies=0;
            desk.WriteClipboard=data=>{payload=data;copies++;};
            list.SelectedItem=second;
            RightClick(text);
            Check(copies==1 && list.SelectedItem==first && payload!=null && payload.GetFileDropList().Count==1 &&
                  payload.GetFileDropList()[0]==initial && payload.GetDataPresent(DataFormats.FileDrop),
                  "right click copies exactly one file without menu, independently of earlier selection");
            Check(((TextBlock)desk.Window.FindName("CopyStatus")).Text.Contains("已复制"),"inline feedback");
            Capture(desk.Window,"selected.png");
            list.SelectedItem=first;
            desk.ScheduleEdit(text,first);
            desk.CancelPendingEdit();
            await Task.Delay(System.Windows.Forms.SystemInformation.DoubleClickTime+50);
            Check(!editor.IsVisible,"cancel delayed edit on double click");
            list.SelectedItem=second;
            ClickName(text);
            await WaitFor(()=>editor.IsVisible,"inline editor opens on single click of filename");
            Check(editor.SelectedText==Path.GetFileNameWithoutExtension(first.Name) && !editor.IsReadOnly,
                "filename selected without extension");
            editor.Text="不应保存";
            KeyPress(editor,Key.Escape);
            Check(!editor.IsVisible && File.Exists(initial) && first.FullPath==initial,"Escape cancels rename");
            desk.ScheduleEdit(text,first);
            await WaitFor(()=>editor.IsVisible,"open editor again");
            editor.Text="新的文件名 2026.12.22";
            await Task.Delay(120);
            Capture(desk.Window,"editing.png");
            KeyPress(editor,Key.Return);
            string target=Path.Combine(Path.GetDirectoryName(initial),"新的文件名 2026.12.22.docx");
            Check(File.Exists(target) && !File.Exists(initial) && first.FullPath==target,"Enter renames on disk and preserves extension");
            await Task.Delay(1100);
            var store=new MarkStore(mark);
            Check(store.Contains(target) && !store.Contains(initial) && list.Items.Cast<Entry>().Single(f=>f.FullPath==target).Ready,
                "deliverable survives refresh and store reload");
            var changed=list.Items.Cast<Entry>().Single(f=>f.FullPath==target);
            row=(DataGridRow)list.ItemContainerGenerator.ContainerFromItem(changed);
            RightClick(row);
            Check(copies==2 && payload.GetFileDropList()[0]==target,"row right click follows new filename");
            var collision=Path.Combine(Path.GetDirectoryName(target),"测试.docx");
            long size=new FileInfo(collision).Length;
            try { store.Rename(changed,"测试"); throw new Exception("overwrote collision"); } catch(IOException) {}
            Check(new FileInfo(collision).Length==size && File.Exists(target),"existing destination untouched");
            foreach(var bad in new[]{"", "CON", "a/b",@"..\other","a:b","x?","a."}) {
                try { store.Rename(changed,bad); throw new Exception("accepted invalid filename"); }
                catch(ArgumentException) {}
            }
            Check(File.Exists(target),"invalid filenames rejected");
            search.Text="新的文件名";
            Click((Button)desk.Window.FindName("Ready"));
            desk.Window.UpdateLayout();
            row=(DataGridRow)list.ItemContainerGenerator.ContainerFromIndex(0);
            list.SelectedItem=list.Items[0];
            payload=null;
            RightClick(row);
            Check(copies==3 && payload.GetFileDropList()[0]==target,"right-click copy in ready view");
            text=Find<TextBlock>(row,t=>Equals(t.Tag,"filename"));
            editor=Find<TextBox>(row,t=>true);
            desk.ScheduleEdit(text,(Entry)list.Items[0]);
            await WaitFor(()=>editor.IsVisible,"edit directly in ready view");
            editor.Text=Path.GetFileName(initial);
            KeyPress(editor,Key.Return);
            Check(list.Items.Count==0,"renamed file leaves current search results");
            Click(clear);
            await Task.Delay(1100);
            Check(list.Items.Count==1 && ((Entry)list.Items[0]).FullPath==initial && File.Exists(initial),
                "pasted filename does not duplicate extension or lose ready status");
            Check(((TextBlock)desk.Window.FindName("CopyStatus")).Text=="","feedback clears automatically");
            Click((Button)desk.Window.FindName("All"));
        }
        static async Task WaitFor(Func<bool> check,string name)
        {
            for(int i=0;i<65 && !check();i++) await Task.Delay(100);
            Check(check(),name);
        }
        static void Capture(Window w,string path)
        {
            w.UpdateLayout();
            var view=new RenderTargetBitmap((int)w.ActualWidth,(int)w.ActualHeight,96,96,PixelFormats.Pbgra32);
            view.Render(w);
            var enc=new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(view));
            using(var f=File.Create(path)) enc.Save(f);
        }
        [STAThread]
        public static int Main(string[] args)
        {
            if(args.Contains("--summary")) {
                var watch=System.Diagnostics.Stopwatch.StartNew();
                var all=new List<Entry>();
                foreach(var src in Source.Discover().Where(r=>Directory.Exists(r.Root))) {
                    var items=Catalog.Read(src);
                    Console.WriteLine("{0} {1} files after {2}ms",src.Label,items.Count,watch.ElapsedMilliseconds);
                    all.AddRange(items);
                }
                Console.WriteLine("Total {0}",all.Count);
                foreach(var item in all.OrderByDescending(f=>f.Updated).Take(18))
                    Console.WriteLine("{0} {1} {2} {3}",item.SourceName,item.Badge,item.DateText,item.Size);
                return 0;
            }
            var temp=Path.Combine(Path.GetTempPath(),"DocDesk-test-"+Guid.NewGuid().ToString("N"));
            var inbox=Path.Combine(temp,"files");
            var work=Path.Combine(temp,"output");
            Directory.CreateDirectory(inbox);
            Directory.CreateDirectory(work);
            var mark=Path.Combine(temp,"marked.txt");
            var sources=new[]{new Source(inbox,"微信",true),new Source(work,"Codex",true),new Source(inbox,"下载",false)};
            string[] names={"开题报告_修订版.docx","设备清单.xlsx","设计说明书_校对.pdf","实习总结.docx","答辩演示.pptx","项目进度表.xlsx","调研材料.pdf","毕业设计总装图.dwg","附件材料.zip","计划书.docx","文稿.docx","测试.pdf","测试.docx"};
            for (int i=0;i<names.Length;i++) {
                var p=Path.Combine(i%2==0?work:inbox,names[i]);
                File.WriteAllBytes(p,new byte[76801*(i+1)]);
                File.SetCreationTime(p,DateTime.Now.AddMinutes(-i*45));
                File.SetLastWriteTime(p,DateTime.Now.AddMinutes(-i*45));
            }
            File.WriteAllText(Path.Combine(inbox,"~$正在编辑.docx"),"");
            File.WriteAllText(Path.Combine(inbox,"忽略.pdf.crdownload"),"");
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            int result=1;
            try {
                using(var desk=new Desk(()=>sources,new MarkStore(mark))) {
                    var w=desk.Window;
                    w.WindowStartupLocation=WindowStartupLocation.Manual;
                    w.ShowInTaskbar=false;
                    w.Left=-20000; w.Top=-20000;
                    var list=(DataGrid)w.FindName("List");
                    w.ContentRendered+=async (s,e)=>{
                        if(w.Tag!=null) return;
                        w.Tag="started";
                        try {
                            await WaitFor(()=>list.Items.Count==names.Length,"dedupe and ignore temporary files");
                            Console.WriteLine("Alt+Q registered: "+desk.Registered);
                            await Task.Delay(250);
                            w.UpdateLayout();
                            var first=(Entry)list.Items[0];
                            var row=(DataGridRow)list.ItemContainerGenerator.ContainerFromIndex(0);
                            Click(MarkButton(row));
                            Check(first.Ready && new MarkStore(mark).Contains(first.FullPath),"button and persisted mark");
                            await Task.Delay(100);
                            Capture(w,"preview.png");
                            await TestActions(desk,list,first,mark);
                            w.Height=390; w.Width=770;
                            w.UpdateLayout();
                            var scroll=Find<ScrollViewer>(list,x=>true);
                            Check(scroll.ScrollableHeight>0,"list scrolls with compact layout");
                            scroll.ScrollToBottom();
                            w.UpdateLayout();
                            await Task.Delay(150);
                            Check(scroll.VerticalOffset>0 && list.ItemContainerGenerator.ContainerFromIndex(names.Length-1)!=null,
                                "last file accessible after scrolling");
                            Capture(w,"compact.png");
                            scroll.ScrollToTop();
                            w.Height=576; w.Width=940;
                            w.UpdateLayout();
                            first=(Entry)list.Items[0];
                            Click((Button)w.FindName("Ready"));
                            Check(list.Items.Count==1 && ((Entry)list.Items[0]).Ready,"ready only");
                            var month=Directory.CreateDirectory(Path.Combine(inbox,"month"));
                            var search=(TextBox)w.FindName("Search");
                            search.Text="报告";
                            var clone=Path.Combine(month.FullName,first.Name);
                            File.WriteAllText(clone,"demo");
                            await Task.Delay(1600);
                            Check(list.Items.Count==1,"same name in a different folder stays unmarked");
                            Click((Button)w.FindName("All"));
                            await WaitFor(()=>list.Items.Count==2,"active query includes new files");
                            search.Clear();
                            await WaitFor(()=>list.Items.Count==names.Length+1,"new subfolder and file");
                            Check(list.Items.Cast<Entry>().Single(f=>f.FullPath==clone).Ready==false,"separate path");
                            File.AppendAllText(clone,"!!");
                            await WaitFor(()=>list.Items.Cast<Entry>().Single(f=>f.FullPath==clone).Bytes==6,"modified size");
                            string renamed=Path.Combine(month.FullName,"更名.pdf");
                            File.Move(clone,renamed);
                            await WaitFor(()=>list.Items.Cast<Entry>().Any(f=>f.FullPath==renamed),"rename");
                            File.Delete(renamed);
                            await WaitFor(()=>list.Items.Count==names.Length,"delete");
                            Click((Button)w.FindName("Ready"));
                            w.UpdateLayout();
                            Click(MarkButton((DataGridRow)list.ItemContainerGenerator.ContainerFromIndex(0)));
                            Check(list.Items.Count==0 && !new MarkStore(mark).Contains(first.FullPath) && File.Exists(first.FullPath),"unmark and preserve file");
                            Click((Button)w.FindName("Hide"));
                            Check(!w.IsVisible,"hide to tray");
                            PostMessage(new WindowInteropHelper(w).Handle,0x312,(IntPtr)0x2771,(IntPtr)0x510001);
                            await WaitFor(()=>w.IsVisible,"WM_HOTKEY reveal");
                            result=0;
                        } catch(Exception ex) {Console.WriteLine(ex);}
                        finally {desk.Exit();}
                    };
                    app.Run(w);
                }
            } catch(Exception ex) {Console.WriteLine(ex);}
            finally {Directory.Delete(temp,true);}
            return result;
        }
    }
}
