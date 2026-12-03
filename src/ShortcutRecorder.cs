using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Pisces
{
    // Installed only while a focused Record button is armed. This also lets the user
    // try a registered chord without launching its normal action during recording.
    internal sealed class ShortcutCapture : IDisposable
    {
        delegate IntPtr KeyboardHook(int code,IntPtr message,IntPtr data);
        [DllImport("user32.dll",SetLastError=true)] static extern IntPtr SetWindowsHookEx(int type,KeyboardHook callback,IntPtr module,uint thread);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook,int code,IntPtr message,IntPtr data);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);

        readonly IntPtr owner;
        readonly KeyboardHook callback;
        readonly Dispatcher dispatcher=Dispatcher.CurrentDispatcher;
        readonly Action<string,string> preview;
        readonly Action<Shortcut,FocusNavigationDirection?> finish;
        readonly HashSet<int> down=new HashSet<int>(),heldBefore=new HashSet<int>();
        IntPtr hook;
        Shortcut candidate;
        bool invalid,ending;

        public ShortcutCapture(IntPtr owner,Action<string,string> preview,Action<Shortcut,FocusNavigationDirection?> finish)
        {
            this.owner=owner;this.preview=preview;this.finish=finish;
            foreach(int vk in new[]{0xa0,0xa1,0xa2,0xa3,0xa4,0xa5,0x5b,0x5c})
                if(GetAsyncKeyState(vk)<0){down.Add(vk);heldBefore.Add(vk);}
            callback=Receive;
            hook=SetWindowsHookEx(13,callback,GetModuleHandle(null),0);
            if(hook==IntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        static uint Modifier(int vk)
        {
            switch(vk){
                case 0x12:case 0xa4:case 0xa5:return 1;
                case 0x11:case 0xa2:case 0xa3:return 2;
                case 0x10:case 0xa0:case 0xa1:return 4;
                case 0x5b:case 0x5c:return 8;
                default:return 0;
            }
        }
        void Post(Action update)
        {
            dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(delegate {if(hook!=IntPtr.Zero)update();}));
        }
        void End(Shortcut value,FocusNavigationDirection? navigation=null){ending=true;Post(()=>finish(value,navigation));}
        IntPtr Receive(int code,IntPtr message,IntPtr data)
        {
            if(code<0 || ending || Native.GetForegroundWindow()!=owner)return CallNextHookEx(hook,code,message,data);
            int vk=Marshal.ReadInt32(data),msg=message.ToInt32();
            bool release=msg==0x101 || msg==0x105;
            if(!release && msg!=0x100 && msg!=0x104)return CallNextHookEx(hook,code,message,data);
            bool passthrough=false;
            if(release)
            {
                if(!down.Remove(vk))return CallNextHookEx(hook,code,message,data);
                passthrough=heldBefore.Remove(vk);
            }
            else if(!down.Add(vk))return new IntPtr(1);
            uint mask=0;
            foreach(int key in down)mask|=Modifier(key);
            if(!release && vk==0x1b && mask==0)End(null);
            else if(!release && vk==0x09 && (mask==0 || mask==4))End(null,mask==4?FocusNavigationDirection.Previous:FocusNavigationDirection.Next);
            else if(!release && Modifier(vk)==0 && !invalid)
            {
                string error=null;
                if(candidate!=null)error="一次只录制一个主键。松开后可重试。";
                else try {candidate=Shortcut.FromKey(KeyInterop.KeyFromVirtualKey(vk),mask);}
                     catch(ArgumentException ex){error=ex.Message;}
                invalid=error!=null;
                string keys=invalid?"":candidate.Name;
                Post(()=>preview(keys,error));
            }
            else if(down.Count==0 && candidate!=null && !invalid)End(candidate);
            else if(down.Count==0 && invalid){candidate=null;invalid=false;}
            else if(candidate==null && !invalid)
            {
                string keys=Shortcut.ModifierNames(mask);
                Post(()=>preview(keys,null));
            }
            return passthrough?CallNextHookEx(hook,code,message,data):new IntPtr(1);
        }
        public void Dispose()
        {
            if(hook!=IntPtr.Zero){UnhookWindowsHookEx(hook);hook=IntPtr.Zero;}
        }
    }

    internal sealed partial class LensWindow
    {
        const string ShortcutInstructions="点击「录制」，按下组合键后松开。保存设置后生效。";
        const string RecordingInstructions="按下组合键后松开，也可单独按功能键。Esc 取消。";
        ShortcutCapture shortcutCapture;
        Button recordingShortcut;

        void WireShortcutRecorder()
        {
            var merge=Part<CheckBox>("MergeShortcuts");
            RoutedEventHandler changeMode=delegate {
                if(draft==null)return;
                draft.MergeShortcuts=merge.IsChecked==true;
                RefreshShortcutButtons();
            };
            merge.Checked+=changeMode;merge.Unchecked+=changeMode;
            foreach(string name in new[]{"SelectShortcut","SnipShortcut"})
            {
                var button=Part<Button>(name);
                button.Click+=delegate {
                    if(recordingShortcut==button){StopShortcutRecording();return;}
                    StopShortcutRecording();
                    button.Focus();
                    try
                    {
                        shortcutCapture=new ShortcutCapture(host.Handle,ShowRecordedKeys,FinishShortcutRecording);
                        recordingShortcut=button;
                        Part<Button>("SwapShortcuts").Visibility=Visibility.Collapsed;
                        ShowRecordedKeys("",null);
                    }
                    catch(Win32Exception){Part<TextBlock>("ShortcutHint").Text="无法开始录制，请再试一次。";}
                };
                button.LostKeyboardFocus+=delegate {if(recordingShortcut==button)StopShortcutRecording();};
            }
            Deactivated+=delegate {StopShortcutRecording();};
            Part<StackPanel>("SectionKeys").IsVisibleChanged+=delegate {
                if(!Part<StackPanel>("SectionKeys").IsVisible){StopShortcutRecording();if(draft!=null)RefreshShortcutButtons();}
            };
            Click("SwapShortcuts",delegate {
                string previous=draft.SelectKey;
                draft.SelectKey=draft.SnipKey;draft.SnipKey=previous;
                RefreshShortcutButtons("已交换，保存设置后生效。");
            });
        }
        void StopShortcutRecording()
        {
            if(shortcutCapture==null)return;
            shortcutCapture.Dispose();shortcutCapture=null;recordingShortcut=null;
            if(draft!=null)RefreshShortcutButtons();
        }
        void ShowRecordedKeys(string keys,string error)
        {
            PaintShortcut(recordingShortcut,keys,true);
            Part<TextBlock>("ShortcutHint").Text=error??RecordingInstructions;
        }
        void FinishShortcutRecording(Shortcut value,FocusNavigationDirection? navigation)
        {
            var target=recordingShortcut;
            StopShortcutRecording();
            if(navigation.HasValue && target!=null)target.MoveFocus(new TraversalRequest(navigation.Value));
            if(value==null || target==null || draft==null)return;
            bool selection=target.Name=="SelectShortcut";
            if(!registered.ContainsKey(value.Name))
            {
                const int probe=0x3fff;
                if(!Native.RegisterHotKey(host.Handle,probe,0x4000u|value.Modifiers,value.VirtualKey))
                {
                    RefreshShortcutButtons(value.Name+" 已被其他程序占用或由系统保留。请重新录制。");return;
                }
                Native.UnregisterHotKey(host.Handle,probe);
            }
            if(draft.MergeShortcuts && selection && value.Name==draft.SnipKey)
                draft.SnipKey=draft.SelectKey;
            else if(value.Name==(selection?draft.SnipKey:draft.SelectKey))
            {
                RefreshShortcutButtons(value.Name+" 已用于"+(selection?"截图翻译":"划词翻译")+"。");
                Part<Button>("SwapShortcuts").Visibility=Visibility.Visible;return;
            }
            if(selection)draft.SelectKey=value.Name;else draft.SnipKey=value.Name;
            RefreshShortcutButtons("已录制 "+value.Name+"，保存设置后生效。");
        }
        void RefreshShortcutButtons(string hint=ShortcutInstructions)
        {
            Part<StackPanel>("SeparateShortcuts").Visibility=draft.MergeShortcuts ? Visibility.Collapsed : Visibility.Visible;
            Part<Label>("SelectShortcutLabel").Content=draft.MergeShortcuts ? "划词和截图" : "划词翻译";
            PaintShortcut(Part<Button>("SelectShortcut"),draft.SelectKey,false);
            PaintShortcut(Part<Button>("SnipShortcut"),draft.SnipKey,false);
            Part<TextBlock>("ShortcutHint").Text=hint;
            Part<Button>("SwapShortcuts").Visibility=Visibility.Collapsed;
        }
        void PaintShortcut(Button button,string keys,bool listening)
        {
            var row=new WrapPanel {VerticalAlignment=VerticalAlignment.Center};
            foreach(string key in keys.Split(new[]{'+'},StringSplitOptions.RemoveEmptyEntries))
            {
                var cap=new Border {CornerRadius=new CornerRadius(4),BorderThickness=new Thickness(1),
                    Padding=new Thickness(6,1,6,2),Margin=new Thickness(0,0,4,0)};
                cap.SetResourceReference(Border.BorderBrushProperty,"Line");
                cap.Child=new TextBlock {Text=key,FontSize=12,FontWeight=FontWeights.SemiBold};
                row.Children.Add(cap);
            }
            var action=new TextBlock {Text=listening?"正在录制…":"录制",VerticalAlignment=VerticalAlignment.Center,
                Margin=new Thickness(4,0,1,0),FontSize=12};
            action.SetResourceReference(TextBlock.ForegroundProperty,"Accent");
            row.Children.Add(action);button.Content=row;
            string label=button.Name=="SelectShortcut"?(draft.MergeShortcuts?"划词和截图":"划词翻译"):"截图翻译";
            AutomationProperties.SetName(button,label+"，"+action.Text+" "+keys);
        }
    }
}
