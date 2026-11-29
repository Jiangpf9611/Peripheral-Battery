using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PeriBatt {
sealed class PeriBattRuntime:ApplicationContext {
 readonly BatteryMonitor monitor=new BatteryMonitor();
 readonly MainWindow window=new MainWindow();
 readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer();
 readonly BatteryAlerts alerts;
 readonly DesktopEvents desktop;
 readonly WindowsBatteryNotifications notifications;
 readonly RegisteredWaitHandle activation;
 CancellationTokenSource reading;
 Task<BatterySnapshot> pending;
 DateTimeOffset? nextRead,discoveryAt;
 bool force,asleep,ending;

 public PeriBattRuntime(EventWaitHandle activate,bool background){
 var path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
 "PeriBatt","low_battery_alerts.json");
 alerts=new BatteryAlerts(path);
 window.AlertText=id=>alerts.Tooltip(id,DateTimeOffset.UtcNow);
 window.RefreshRequested+=(s,e)=>Refresh(true);
 window.FormClosing+=OnClosing;
 var handle=window.Handle;
 desktop=new DesktopEvents(window,Show,Exit,()=>Refresh(false),PowerChanged,Shutdown);
 notifications=new WindowsBatteryNotifications(desktop.Notify);
 activation=ThreadPool.RegisterWaitForSingleObject(activate,(state,timedOut)=>{
 try{window.BeginInvoke((Action)Show);}catch(InvalidOperationException){}
 },null,Timeout.Infinite,false);
 timer.Tick+=Tick;
 if(!background||!desktop.AddIcon())Show();
 Refresh(true);
 }

 void Show(){if(!ending)window.ShowFromTray();}

 void Refresh(bool immediate){
 if(ending)return;
 var due=DateTimeOffset.UtcNow;
 if(immediate)force=true;
 if(!force)due=due.AddMilliseconds(750);
 discoveryAt=due;
 Schedule();
 }

 void Schedule(){
 timer.Stop();
 if(ending||asleep||pending!=null)return;
 var due=discoveryAt??nextRead;
 if(nextRead.HasValue&&(!due.HasValue||nextRead<due))due=nextRead;
 if(!due.HasValue)return;
 timer.Interval=(int)Math.Max(1,Math.Min(int.MaxValue,Math.Ceiling((due.Value-DateTimeOffset.UtcNow).TotalMilliseconds)));
 timer.Start();
 }

 async void Tick(object sender,EventArgs args){
 timer.Stop();
 if(ending||asleep||pending!=null)return;
 var now=DateTimeOffset.UtcNow;
 bool discover=discoveryAt.HasValue&&discoveryAt<=now;
 if(!discover&&(!nextRead.HasValue||nextRead>now)){Schedule();return;}
 bool forced=discover&&force;
 if(discover){discoveryAt=null;force=false;}
 reading=new CancellationTokenSource();
 var token=reading.Token;
 window.SetScanning(forced);
 try{
 pending=Task.Run(()=>monitor.RefreshAsync(discover,forced,token),token);
 var snapshot=await pending;
 if(ending||token.IsCancellationRequested)return;
 nextRead=snapshot.Next;
 foreach(var d in snapshot.Readings)alerts.Observe(d,DateTimeOffset.UtcNow,notifications.Notify);
 alerts.Save(DateTimeOffset.UtcNow);
 window.ApplySnapshot(snapshot.Devices,forced);
 }catch(OperationCanceledException){}
 catch(Exception ex){
 if(!ending){
 window.ScanFailed();
 AppDiagnostics.Write("设备检测未完成",ex);
 nextRead=null;
 if(!discoveryAt.HasValue)discoveryAt=DateTimeOffset.UtcNow+BatteryPolicy.RetryInterval;
 }
 }finally{
 pending=null;
 reading.Dispose();
 reading=null;
 if(ending)ExitThread();
 else{window.SetScanning(false);Schedule();}
 }
 }

 void PowerChanged(bool sleeping){
 if(ending||sleeping==asleep)return;
 asleep=sleeping;
 Schedule();
 }

 void OnClosing(object sender,FormClosingEventArgs e){
 if(e.CloseReason==CloseReason.WindowsShutDown)return;
 if(!ending){e.Cancel=true;if(desktop.AddIcon())window.Hide();}
 }

 void Exit(){
 if(ending)return;
 ending=true;
 timer.Stop();
 if(reading!=null)reading.Cancel();
 if(pending==null)ExitThread();
 }

 void Shutdown(){
 Exit();
 // The worker never waits on the UI thread. Let pending HID cancellation finish
 // while Windows is ending the session.
 if(pending!=null){try{pending.GetAwaiter().GetResult();}catch(OperationCanceledException){}
 catch(Exception ex){AppDiagnostics.Write("关闭时设备检测结束失败",ex);}}
 ExitThread();
 }

 protected override void Dispose(bool disposing){
 if(disposing){
 activation.Unregister(null);
 timer.Dispose();
 alerts.Save(DateTimeOffset.UtcNow);
 desktop.Dispose();
 window.Dispose();
 }
 base.Dispose(disposing);
 }
}
}
