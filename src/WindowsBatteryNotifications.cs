using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace PeriBatt {
sealed class WindowsBatteryNotifications {
 const string AppId="PeriBatt.Desktop";
 const string Title="PeriBatt · 外设电量过低";
 const int NotFound=unchecked((int)0x80070490);
 readonly Func<string,bool> showBalloon;
 ToastNotifier notifier;
 string logoUri;

 [DllImport("shell32.dll",CharSet=CharSet.Unicode)]
 static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

 public static void SetAppIdentity(){
 SetCurrentProcessExplicitAppUserModelID(AppId);
 }

 public WindowsBatteryNotifications(Func<string,bool> showBalloon){
 this.showBalloon=showBalloon;
 }

 public bool Notify(string message){
 try{
 if(notifier==null)Register();
 if(IsDisabled()){
 AppDiagnostics.Write("Windows 应用通知已关闭，改用托盘通知",null);
 return showBalloon(message);
 }
 var xml=new XmlDocument();
 xml.LoadXml("<toast><visual><binding template='ToastGeneric'><text/><text/><image placement='appLogoOverride'/></binding></visual></toast>");
 var text=xml.GetElementsByTagName("text");
 text.Item(0).InnerText=Title;
 text.Item(1).InnerText=message;
 ((XmlElement)xml.GetElementsByTagName("image").Item(0)).SetAttribute("src",logoUri);
 notifier.Show(new ToastNotification(xml));
 return true;
 }catch(Exception ex){
 // Retain the native tray fallback if the Windows toast API is unavailable.
 AppDiagnostics.Write("Windows 应用通知提交失败",ex);
 return showBalloon(message);
 }
 }

 bool IsDisabled(){
 try{return notifier.Setting!=NotificationSetting.Enabled;}
 catch(Exception ex){
 // Windows can report no settings entry until the first notification is sent.
 if(ex.HResult!=NotFound)throw;
 return false;
 }
 }

 void Register(){
 var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"PeriBatt");
 Directory.CreateDirectory(folder);
 var path=Path.Combine(folder,"notification-icon.png");
 // Refresh the dedicated file from the embedded brand resource on first use.
 using(var image=typeof(WindowsBatteryNotifications).Assembly.GetManifestResourceStream("PeriBatt.png"))
 using(var file=File.Create(path))image.CopyTo(file);
 logoUri=new Uri(path).AbsoluteUri;
 using(var key=Registry.CurrentUser.CreateSubKey(@"Software\Classes\AppUserModelId\"+AppId)){
 key.SetValue("DisplayName","PeriBatt");
 key.SetValue("IconUri",path);
 // This informational notification does not register a COM activation server.
 // A stable stub lets Windows retain the toast in Notification Center.
 key.SetValue("CustomActivator","{D6E7D4CF-3873-4429-B6F6-A312FC1ACA4D}");
 }
 notifier=ToastNotificationManager.CreateToastNotifier(AppId);
 }
}
}
