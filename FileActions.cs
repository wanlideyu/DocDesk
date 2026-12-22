using System;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace DocDesk
{
    internal sealed partial class Desk
    {
        // The injectable sink lets the UI tests check the actual Windows file-drop
        // payload without replacing whatever is currently on the user's clipboard.
        internal Action<DataObject> WriteClipboard = data=>Clipboard.SetDataObject(data,true);
        readonly DispatcherTimer editTimer=new DispatcherTimer(DispatcherPriority.Input);
        readonly DispatcherTimer feedbackTimer=new DispatcherTimer(DispatcherPriority.Background);
        TextBlock pressedLabel, pendingLabel;
        Entry pendingItem, editing;
        TextBox editor;
        Border editorFrame;

        void SetupFileActions()
        {
            feedbackTimer.Tick+=(s,e)=>{
                feedbackTimer.Stop();
                Get<TextBlock>("CopyStatus").Text="";
            };
            editTimer.Interval=TimeSpan.FromMilliseconds(System.Windows.Forms.SystemInformation.DoubleClickTime);
            editTimer.Tick+=(s,e)=>{
                var label=pendingLabel;
                var item=pendingItem;
                CancelPendingEdit();
                if(label!=null && label.IsVisible && label.DataContext==item && grid.SelectedItem==item)
                    BeginEdit(label,item);
            };
            Window.PreviewMouseDown+=(s,e)=>{
                CancelPendingEdit();
                if(editor!=null && !editorFrame.IsMouseOver) EndEdit(true);
            };
            Window.Deactivated+=(s,e)=>CancelPendingEdit();
            Window.IsVisibleChanged+=(s,e)=>{
                if(!Window.IsVisible) {CancelPendingEdit(); EndEdit(false);}
            };
            grid.PreviewMouseLeftButtonUp+=(s,e)=>{
                var label=pressedLabel;
                var item=label?.DataContext as Entry;
                pressedLabel=null;
                dragItem=null;
                if(item==null || !Equals(label.Tag,"filename") || editor!=null) return;
                if(Ancestor<TextBlock>(e.OriginalSource)!=label) {
                    var point=e.GetPosition(label);
                    if(point.X<0 || point.X>label.ActualWidth || point.Y<0 || point.Y>label.ActualHeight) return;
                }
                ScheduleEdit(label,item);
            };
            grid.PreviewMouseRightButtonUp+=(s,e)=>{
                var row=Ancestor<DataGridRow>(e.OriginalSource);
                if(!(row?.Item is Entry item)) return;
                e.Handled=true;
                grid.SelectedItem=item;
                CopyFile(item);
            };
            grid.PreviewKeyDown+=(s,e)=>{
                CancelPendingEdit();
                if(editor!=null) return;
                if(e.Key==Key.C && Keyboard.Modifiers==ModifierKeys.Control && grid.SelectedItem is Entry item) {
                    e.Handled=true;
                    CopyFile(item);
                }
            };
        }
        void CopyFeedback(string message,bool success)
        {
            var status=Get<TextBlock>("CopyStatus");
            status.Foreground=success ? Brushes.SeaGreen : Brushes.Firebrick;
            status.Text=message;
            feedbackTimer.Stop();
            feedbackTimer.Interval=TimeSpan.FromMilliseconds(success ? 1350 : 3000);
            feedbackTimer.Start();
        }
        void CopyFile(Entry item)
        {
            try {
                if(!File.Exists(item.FullPath)) { CopyFeedback("复制失败，文件已移动或无法访问",false); return; }
                var data=new DataObject();
                data.SetFileDropList(new StringCollection {item.FullPath});
                WriteClipboard(data);
                CopyFeedback("✓  已复制",true);
            }
            catch(Exception ex) when(ex is ExternalException || ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException) {
                CopyFeedback("复制失败，请重试",false);
            }
        }
        internal void ScheduleEdit(TextBlock label,Entry item)
        {
            CancelPendingEdit();
            pendingLabel=label;
            pendingItem=item;
            editTimer.Start();
        }
        internal void CancelPendingEdit()
        {
            editTimer.Stop();
            pendingLabel=null;
            pendingItem=null;
        }
        void BeginEdit(TextBlock label,Entry item)
        {
            if(editor!=null || !(label.Parent is Grid host)) return;
            editorFrame=host.Children.OfType<Border>().Single(b=>Equals(b.Tag,"editor"));
            editor=(TextBox)((DockPanel)editorFrame.Child).Children.OfType<TextBox>().Single();
            editing=item;
            monitor.Paused=true;
            editorFrame.Visibility=Visibility.Visible;
            editor.Text=Path.GetFileNameWithoutExtension(item.Name);
            editor.PreviewKeyDown+=EditorKey;
            editor.LostKeyboardFocus+=EditorBlur;
            editor.DataContextChanged+=EditorRecycled;
            editor.Unloaded+=EditorUnloaded;
            var box=editor;
            box.Focus();
            box.SelectAll();
        }
        void EditorKey(object sender,KeyEventArgs e)
        {
            if(e.Key!=Key.Return && e.Key!=Key.Escape) return;
            e.Handled=true;
            EndEdit(e.Key==Key.Return);
            grid.Focus();
        }
        void EditorBlur(object sender,KeyboardFocusChangedEventArgs e)
        {
            if(editor!=null && !editor.IsKeyboardFocusWithin && editor.ContextMenu?.IsOpen!=true)
                EndEdit(Window.IsActive && Window.IsVisible);
        }
        void EditorRecycled(object sender,DependencyPropertyChangedEventArgs e) => EndEdit(false);
        void EditorUnloaded(object sender,RoutedEventArgs e) => EndEdit(false);
        internal void EndEdit(bool commit)
        {
            if(editor==null) return;
            var entry=editing;
            var input=editor.Text;
            editor.PreviewKeyDown-=EditorKey;
            editor.LostKeyboardFocus-=EditorBlur;
            editor.DataContextChanged-=EditorRecycled;
            editor.Unloaded-=EditorUnloaded;
            editor=null;
            editing=null;
            editorFrame.Visibility=Visibility.Collapsed;
            editorFrame=null;
            monitor.Paused=false;
            if(!commit || input==Path.GetFileNameWithoutExtension(entry.Name)) return;
            try { marks.Rename(entry,input); }
            catch(Exception ex) when(ex is IOException || ex is ArgumentException || ex is UnauthorizedAccessException || ex is NotSupportedException) {
                MessageBox.Show(Window,ex.Message,"文稿台 · 重命名",MessageBoxButton.OK,MessageBoxImage.Warning);
            }
            finally {
                if(!Matches(entry)) ShowView(filtered,true);
                monitor.Rescan();
            }
        }
    }
}
