using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows.Forms;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace PeriBatt {
sealed class DesktopEvents:NativeWindow,IDisposable {
 const int TrayMessage=0x8001;
 const uint Add=0,Modify=1,Delete=2,SetVersion=4;
 const uint IconFlags=1|2|4|0x80;
 const uint BalloonInfo=0x10,UseCustomBalloonIcon=4,UseLargeBalloonIcon=0x20;
 const uint ImageIcon=1;
 readonly int taskbarCreated=RegisterWindowMessage("TaskbarCreated");
 readonly Form window;
 readonly Icon smallIcon;
 readonly ContextMenuStrip menu=new ContextMenuStrip();
 readonly DeviceWatcher classic,le;
 readonly Action show,exit;
 readonly Action changed;
 readonly Action<bool> power;
 readonly Action shutdown;
 IntPtr registration;
 bool added,disposed;

 [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
 struct TrayData {
 public int Size;
 public IntPtr Window;
 public uint Id,Flags,Callback;
 public IntPtr Icon;
 [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string Tip;
 public uint State,StateMask;
 [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] public string Text;
 public uint VersionOrTimeout;
 [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)] public string Title;
 public uint InfoFlags;
 public Guid Guid;
 public IntPtr BalloonIcon;
 }

 [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
 struct InterfaceFilter {
 public int Size,Type,Reserved;
 public Guid Class;
 public short Name;
 }

 [DllImport("shell32.dll",CharSet=CharSet.Unicode)] static extern bool Shell_NotifyIcon(uint message,ref TrayData data);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int RegisterWindowMessage(string name);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr RegisterDeviceNotification(IntPtr window,ref InterfaceFilter filter,uint flags);
 [DllImport("user32.dll")] static extern bool UnregisterDeviceNotification(IntPtr handle);
 [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
 [DllImport("user32.dll")] static extern IntPtr CopyImage(IntPtr image,uint type,int width,int height,uint flags);
 [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);

 public DesktopEvents(Form window,Action show,Action exit,Action changed,Action<bool> power,Action shutdown){
 this.window=window;this.show=show;this.exit=exit;this.changed=changed;this.power=power;this.shutdown=shutdown;
 using(var stream=typeof(DesktopEvents).Assembly.GetManifestResourceStream("PeriBatt.Tray.ico"))
 smallIcon=new Icon(stream,SystemInformation.SmallIconSize);
 menu.Items.Add("打开 PeriBatt",null,(s,e)=>show());
 menu.Items.Add("退出 PeriBatt",null,(s,e)=>exit());
 CreateHandle(new CreateParams{Caption="PeriBatt 后台",Style=unchecked((int)0x80000000),ExStyle=0x80});
 AddIcon();
 var filter=new InterfaceFilter{Size=Marshal.SizeOf(typeof(InterfaceFilter)),Type=5};
 registration=RegisterDeviceNotification(Handle,ref filter,4);
 classic=Watch(BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected));
 le=Watch(BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected));
 }

 DeviceWatcher Watch(string selector){
 try{
 var watcher=DeviceInformation.CreateWatcher(selector,null,DeviceInformationKind.AssociationEndpoint);
 watcher.Added+=OnAdded;
 watcher.Removed+=OnRemoved;
 watcher.EnumerationCompleted+=OnEnumerated;
 watcher.Start();
 return watcher;
 }catch(Exception ex){AppDiagnostics.Write("蓝牙连接监听启动失败",ex);return null;}
 }

 void OnAdded(DeviceWatcher watcher,DeviceInformation device){
 if(watcher.Status==DeviceWatcherStatus.EnumerationCompleted)QueueChange();
 }

 void OnRemoved(DeviceWatcher watcher,DeviceInformationUpdate device){QueueChange();}
 void OnEnumerated(DeviceWatcher watcher,object args){QueueChange();}
 void QueueChange(){
 if(disposed)return;
 try{window.BeginInvoke((Action)(()=>{if(!disposed)changed();}));}
 catch(InvalidOperationException){}
 }

 TrayData Data(){
 return new TrayData{Size=Marshal.SizeOf(typeof(TrayData)),Window=Handle,Id=1,Callback=TrayMessage};
 }

 public bool AddIcon(){
 if(added)return true;
 var data=Data();
 data.Flags=IconFlags;
 data.Icon=smallIcon.Handle;
 data.Tip="PeriBatt";
 added=Shell_NotifyIcon(Add,ref data);
 if(added){
 data.VersionOrTimeout=4;
 Shell_NotifyIcon(SetVersion,ref data);
 }
 return added;
 }

 public bool Notify(string message){
 if(!AddIcon())return false;
 var data=Data();
 data.Flags=BalloonInfo;
 data.Title="PeriBatt · 外设电量过低";
 data.Text=message;
 // Shell requires a large custom icon at the system's current icon dimensions.
 var size=SystemInformation.IconSize;
 var icon=CopyImage(window.Icon.Handle,ImageIcon,size.Width,size.Height,0);
 if(icon==IntPtr.Zero)return false;
 try{
 data.InfoFlags=UseCustomBalloonIcon|UseLargeBalloonIcon;
 data.Icon=smallIcon.Handle;
 data.BalloonIcon=icon;
 return Shell_NotifyIcon(Modify,ref data);
 }finally{DestroyIcon(icon);}
 }

 protected override void WndProc(ref Message m){
 if(m.Msg==TrayMessage){
 int code=(int)(m.LParam.ToInt64()&0xffff);
 if(code==0x203||code==0x401||code==0x405)show();
 if(code==0x7b||code==0x205){
 SetForegroundWindow(Handle);
 menu.Show(Cursor.Position);
 }
 return;
 }
 if(m.Msg==taskbarCreated){added=false;AddIcon();}
 if(m.Msg==0x219){
 long code=m.WParam.ToInt64();
 if(code==0x8000||code==0x8004||code==7)changed();
 }
 if(m.Msg==0x218){
 long code=m.WParam.ToInt64();
 if(code==4)power(true);
 if(code==18||code==7)power(false);
 }
 if(m.Msg==0x16&&m.WParam!=IntPtr.Zero)shutdown();
 base.WndProc(ref m);
 }

 void Stop(DeviceWatcher watcher){
 if(watcher==null)return;
 watcher.Added-=OnAdded;
 watcher.Removed-=OnRemoved;
 watcher.EnumerationCompleted-=OnEnumerated;
 if(watcher.Status==DeviceWatcherStatus.Started||watcher.Status==DeviceWatcherStatus.EnumerationCompleted)watcher.Stop();
 }

 public void Dispose(){
 if(disposed)return;
 disposed=true;
 Stop(classic);
 Stop(le);
 if(registration!=IntPtr.Zero)UnregisterDeviceNotification(registration);
 if(added){var data=Data();Shell_NotifyIcon(Delete,ref data);}
 DestroyHandle();
 menu.Dispose();
 smallIcon.Dispose();
 }
}
}
