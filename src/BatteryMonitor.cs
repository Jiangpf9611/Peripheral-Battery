using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PeriBatt {
sealed class BatteryTarget {
 public readonly string Key;
 public readonly Device Template;
 public string SourceKey;
 public Func<Device,CancellationToken,Task> Read;
 public Device Sample,LastSuccessful;
 public DateTimeOffset CheckedAt;
 public TimeSpan? Period;
 public DateTimeOffset? Due{get{return CheckedAt+Period;}}

 public BatteryTarget(string key,Device template){Key=key;Template=template;}

 public void RecordReading(Device sample,DateTimeOffset now){
 CheckedAt=now;
 Period=BatteryPolicy.Interval(sample);
 if(Period.HasValue)LastSuccessful=sample;
 else if(Read!=null&&sample.Outcome!=QueryOutcome.NoBatteryChannel&&sample.State!=DeviceState.Disconnected){
 Period=BatteryPolicy.RetryInterval;
 if(LastSuccessful!=null){
 var last=LastSuccessful;
 sample.Kind=last.Kind;
 sample.Percent=last.Percent;
 sample.NativeBatteryLevel=last.NativeBatteryLevel;
 sample.Level=last.Level;
 sample.LevelCount=last.LevelCount;
 sample.LevelLabel=last.LevelLabel;
 sample.ReadTimestamp=last.ReadTimestamp;
 sample.Charging=false;
 sample.Freshness=Freshness.Stale;
 sample.State=DeviceState.Online;
 }
 }else LastSuccessful=null;
 Sample=sample;
 }
}

sealed class BatterySnapshot {
 public List<Device> Devices;
 public List<Device> Readings;
 public DateTimeOffset? Next;
}

sealed class BatteryMonitor {
 readonly BatteryManager manager=new BatteryManager();
 List<BatteryTarget> targets=new List<BatteryTarget>();

 public async Task<BatterySnapshot> RefreshAsync(bool discover,bool force,CancellationToken token){
 if(discover){
 var found=await manager.DiscoverAsync(token).ConfigureAwait(false);
 var previous=targets.GroupBy(t=>t.Key,StringComparer.OrdinalIgnoreCase)
 .ToDictionary(g=>g.Key,g=>g.First(),StringComparer.OrdinalIgnoreCase);
 foreach(var target in found){
 BatteryTarget old;
 if(!previous.TryGetValue(target.Key,out old)||old.Sample==null||old.Sample.State==DeviceState.Disconnected)continue;
 // A temporarily missing Windows battery property does not remove a known read channel.
 if(target.Read==null&&old.Read!=null){
 target.Read=old.Read;
 target.SourceKey=old.SourceKey;
 }
 if(!string.Equals(target.SourceKey,old.SourceKey,StringComparison.OrdinalIgnoreCase))continue;
 target.Sample=old.Sample;
 target.LastSuccessful=old.LastSuccessful;
 target.CheckedAt=old.CheckedAt;
 target.Period=old.Period;
 }
 targets=found;
 }
 var readings=new HashSet<Device>();
 var now=DateTimeOffset.UtcNow;
 foreach(var target in targets){
 token.ThrowIfCancellationRequested();
 if(target.Sample!=null&&!force&&(!target.Due.HasValue||target.Due>now))continue;
 var sample=target.Template.Copy();
 if(target.Read!=null)await target.Read(sample,token).ConfigureAwait(false);
 token.ThrowIfCancellationRequested();
 target.RecordReading(sample,DateTimeOffset.UtcNow);
 if(target.LastSuccessful==sample)readings.Add(sample);
 }
 // SelectSnapshot rewrites IDs for container aliases. Never mutate the per-source samples.
 var copies=targets.Where(t=>t.Sample!=null&&t.Sample.State!=DeviceState.Disconnected)
 .ToDictionary(t=>t.Sample,t=>t.Sample.Copy());
 var devices=BatteryManager.SelectSnapshot(copies.Values);
 // Device rows are collapsed by physical identity for display. Alerts must still
 // inspect every source that succeeded this cycle, including a non-winning alias.
 var fresh=readings.Where(copies.ContainsKey).Select(d=>copies[d]).ToList();
 return new BatterySnapshot{Devices=devices,Readings=fresh,Next=targets.Min(t=>t.Due)};
 }
}

static class BatteryPolicy {
 public static readonly TimeSpan RetryInterval=TimeSpan.FromMinutes(5);
 static readonly TimeSpan NormalInterval=TimeSpan.FromHours(5);
 static readonly TimeSpan MidInterval=TimeSpan.FromHours(1);
 static readonly TimeSpan LowInterval=TimeSpan.FromMinutes(5);
 const int MidThreshold=20,AlertThreshold=20;
 static bool HasPercent(Device d){
 return d.Kind==BatteryKind.ExactPercent||d.Kind==BatteryKind.EstimatedPercent;
 }
 public static TimeSpan PercentInterval(double value){
 return value>MidThreshold?NormalInterval:MidInterval;
 }
 public static TimeSpan? Interval(Device d){
 if(d.Outcome!=QueryOutcome.Success||d.State!=DeviceState.Online)return null;
 if(HasPercent(d))return PercentInterval(d.Percent);
 if(d.Kind==BatteryKind.DiscreteLevel&&d.NativeBatteryLevel.HasValue)
 return d.NativeBatteryLevel.Value>=2?NormalInterval:LowInterval;
 return null;
 }
 public static bool LowPercent(double value){return value<=AlertThreshold;}
 public static bool Low(Device d){
 return HasPercent(d)&&LowPercent(d.Percent)||
 d.Kind==BatteryKind.DiscreteLevel&&d.NativeBatteryLevel==1;
 }
}

sealed class BatteryAlerts {
 [DataContract]
 sealed class History {
 [DataMember(Name="devices")] public Dictionary<string,Entry> Devices;
 }
 [DataContract]
 sealed class Entry {
 [DataMember(Name="last_alert_at")] public string LastAlertAt;
 }
 readonly string path;
 readonly Dictionary<string,DateTimeOffset> times=new Dictionary<string,DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
 readonly DataContractJsonSerializer serializer=new DataContractJsonSerializer(typeof(History),
 new DataContractJsonSerializerSettings{UseSimpleDictionaryFormat=true});
 DateTimeOffset retrySave;
 bool dirty;

 public BatteryAlerts(string path){
 this.path=path;
 try{
 using(var stream=File.OpenRead(path)){
 var history=(History)serializer.ReadObject(stream);
 if(history==null||history.Devices==null)return;
 foreach(var pair in history.Devices){
 DateTimeOffset time;
 if(pair.Value!=null&&DateTimeOffset.TryParse(pair.Value.LastAlertAt,
 System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.AssumeLocal,out time)){
 times[pair.Key]=time;
 }
 }
 }
 }catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
 catch(Exception ex){AppDiagnostics.Write("读取低电量提醒时间失败",ex);}
 }

 public string Tooltip(string id,DateTimeOffset now){
 DateTimeOffset time;
 if(!times.TryGetValue(id,out time))return "暂无低电量提醒记录";
 return "距上次低电量提醒已 "+Math.Max(0,(int)(now-time).TotalDays)+" 天";
 }

 public void Observe(Device d,DateTimeOffset now,Func<string,bool> submit){
 if(!BatteryPolicy.Interval(d).HasValue||d.Charging||!BatteryPolicy.Low(d))return;
 string suffix=d.Kind==BatteryKind.DiscreteLevel?"电量仅剩最后一格，请及时充电。":
 " 电量仅剩 "+d.Percent+"%，请及时充电。";
 string name=d.Name;
 if(name.Length+suffix.Length>255){
 int end=254-suffix.Length;
 if(char.IsHighSurrogate(name[end-1]))end--;
 name=name.Substring(0,end)+"…";
 }
 if(!submit(name+suffix)){
 AppDiagnostics.Write("Windows 未接受低电量通知",null);
 return;
 }
 // XInput slot numbers are reusable and cannot identify a physical controller.
 if(d.Id.StartsWith("xinput:",StringComparison.OrdinalIgnoreCase))return;
 times[d.Id]=now;
 dirty=true;
 Save(now);
 }

 public void Save(DateTimeOffset now){
 if(!dirty||now<retrySave)return;
 string temp=path+".tmp";
 try{
 Directory.CreateDirectory(Path.GetDirectoryName(path));
 var history=new History{Devices=times.ToDictionary(p=>p.Key,p=>new Entry{LastAlertAt=p.Value.ToString("O")})};
 using(var stream=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None)){
 serializer.WriteObject(stream,history);
 stream.Flush(true);
 }
 if(File.Exists(path))File.Replace(temp,path,null);
 else File.Move(temp,path);
 dirty=false;
 }catch(Exception ex){
 retrySave=now.AddHours(1);
 AppDiagnostics.Write("保存低电量提醒时间失败",ex);
 }
 }
}

static class AppDiagnostics {
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern void OutputDebugString(string message);
 public static void Write(string message,Exception error){
 OutputDebugString("PeriBatt: "+message+(error==null?"":" ("+error.Message+")"));
 }
}
}
