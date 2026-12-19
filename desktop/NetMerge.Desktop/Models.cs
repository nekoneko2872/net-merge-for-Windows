using System;
using System.Collections.Generic;
using System.Linq;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace NetMerge.Desktop;

public sealed class Config
{
    public bool CalibrationPrompted {get;set;}
    public int Schema { get; set; } = 1;
    public string Preset { get; set; } = "speed";
    public string IPv6 { get; set; } = "auto";
    public Dictionary<string, AdapterConfig> Adapters { get; set; } = new();
    public List<AppRule> Rules { get; set; } = new();
}
public sealed class AdapterConfig
{
    public string Mode { get; set; } = "primary";
    public bool Metered { get; set; }
    public double LimitMbps { get; set; }
    public double DownloadMbps { get; set; }
    public double UploadMbps { get; set; }
    public double MonthlyGB { get; set; }
    public int ResetDay { get; set; } = 1;
    public int NotifyPercent { get; set; } = 80;
}
public sealed class AppRule
{
    [System.Text.Json.Serialization.JsonIgnore] public string SavedExecutable {get;set;}="";
    public string Executable { get; set; } = "";
    public string Mode { get; set; } = "auto";
    public string Adapter { get; set; } = "";
    public bool Fallback { get; set; } = true;
    public bool Enabled { get; set; } = true;
}
public sealed class Session
{
    public string URL { get; set; } = "";
    public string Token { get; set; } = "";
    public int PID { get; set; }
    public bool ReadOnly { get; set; }
}
public sealed class Notice
{
    public string ID { get; set; } = "";
    public string Level { get; set; } = "";
    public string Message { get; set; } = "";
    public DateTimeOffset At { get; set; }
}
public sealed class Diagnosis
{
    public string Code { get; set; } = "";
    public string Level { get; set; } = "";
    public string Message { get; set; } = "";
    public string Action { get; set; } = "";
}
public sealed class Owner
{
    public uint PID { get; set; }
    public string Executable { get; set; } = "";
    public string DisplayName => System.IO.Path.GetFileName(Executable) + "  ·  PID " + PID;
    public override string ToString() => DisplayName;
}
public sealed class RuleHit
{
    public string Executable { get; set; } = "";
    public ulong Matches { get; set; }
    public DateTimeOffset LastMatch { get; set; }
}
public sealed class Status
{
    [System.Text.Json.Serialization.JsonIgnore] public string ConnectionLabel {
        get {
            if(Mode=="inspect")return "●  確認モード";
            if(Mode!="merging")return "●  一時停止中";
            int count=Links.Count(x=>x.State=="up"&&!x.Blocked&&x.Mode!="excluded"&&x.Mode!="backup");
            if(count==0)count=Links.Count(x=>x.State=="up"&&!x.Blocked&&x.Mode=="backup");
            return count>1?$"●  通信中 · {count}回線":count==1?"●  通信中 · 1回線":"●  接続状態を確認中";
        }
    }
    public bool CalibrationAvailable {get;set;}
    public int CPUCount { get; set; }
    public int CPUThreads { get; set; }
    public int WorkloadModels { get; set; }
    public int BalancingVersion { get; set; }
    public string Version { get; set; } = "";
    public string Mode { get; set; } = "paused";
    public bool ReadOnly { get; set; }
    public string Preset { get; set; } = "speed";
    public string IPv6 { get; set; } = "";
    public double DownMbps { get; set; }
    public double UpMbps { get; set; }
    public double MemoryMB { get; set; }
    public double CPUPercent { get; set; }
    public int Goroutines { get; set; }
    public List<LinkStatus> Links { get; set; } = new();
    public List<Diagnosis> Diagnoses { get; set; } = new();
    public List<Notice> Notices { get; set; } = new();
    public List<RuleHit> RuleHits { get; set; } = new();
    public ulong UnresolvedFlows { get; set; }
    public string LastError { get; set; } = "";
}
public sealed class LinkStatus
{
    public double AvailableDownloadMbps { get; set; }
    public double AvailableUploadMbps { get; set; }
    public double DownloadCapacityMbps { get; set; }
    public double UploadCapacityMbps { get; set; }
    public double DownloadWeight { get; set; }
    public double UploadWeight { get; set; }
    public double CurrentWeight { get; set; }
    public string BalancingDirection { get; set; } = "mixed";
    public long Busy { get; set; }
    public long Assigned { get; set; }
    public double ViaDownMbps { get; set; }
    public double ViaUpMbps { get; set; }
    public string Name { get; set; } = "";
    public string State { get; set; } = "";
    public string IP { get; set; } = "";
    public string IP6 { get; set; } = "";
    public string Mode { get; set; } = "";
    public double DownMbps { get; set; }
    public double UpMbps { get; set; }
    public double RTTMillis { get; set; }
    public long Active { get; set; }
    public double UsageGB { get; set; }
    public string Period { get; set; } = "";
    public double QuotaGB { get; set; }
    public bool Metered { get; set; }
    public bool Blocked { get; set; }
    public double LimitMbps { get; set; }
}
public sealed class LinkView : INotifyPropertyChanged
{
    public string Name { get; set; } = "";
    public string State { get; set; } = "";
    public string Mode { get; set; } = "";
    public string Down { get; set; } = "";
    public string Up { get; set; } = "";
    public string Latency { get; set; } = "";
    public string Usage { get; set; } = "";
    public string Quota { get; set; } = "";
    public long Active { get; set; }
    public string Activity { get; set; } = "";
    public string Weights { get; set; } = "";
    public string Capacities { get; set; } = "";
    public string Headroom { get; set; } = "";
    public string Direction { get; set; } = "";
    public long Assigned { get; set; }
    public void Update(LinkStatus l)
    {
        Name=l.Name;
        State=l.Blocked?"上限到達":l.State switch{"up"=>"接続済み","checking"=>"確認中","no internet"=>"到達できません",_=>l.State};
        Mode=l.Mode switch{"backup"=>"予備","excluded"=>"除外",_=>"通常"};
        Down=$"{l.DownMbps:N1} Mbps";Up=$"{l.UpMbps:N1} Mbps";
        Latency=l.RTTMillis>0?$"{l.RTTMillis:N0} ms":"未測定";
        Usage=$"{l.UsageGB:N3} GB";Quota=l.QuotaGB>0?$"{Math.Max(0,l.QuotaGB-l.UsageGB):N2} / {l.QuotaGB:N1} GB":"上限なし";
        Active=l.Active;Activity=l.CurrentWeight>0?$"{l.Busy} / {l.Active}":$"— / {l.Active}";
        Weights=l.DownloadWeight+l.UploadWeight>0?$"↓{l.DownloadWeight:F2} / ↑{l.UploadWeight:F2}":"未取得";
        Capacities=l.DownloadCapacityMbps+l.UploadCapacityMbps>0?$"↓{l.DownloadCapacityMbps:N1} / ↑{l.UploadCapacityMbps:N1}":"未測定";
        Headroom=l.DownloadCapacityMbps+l.UploadCapacityMbps>0?$"↓{l.AvailableDownloadMbps:N1} / ↑{l.AvailableUploadMbps:N1}":"未測定";
        Direction=l.BalancingDirection switch{"download"=>"下り優先","upload"=>"上り優先",_=>"混在・待機"};Assigned=l.Assigned;
        PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(""));
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}
public sealed class AdapterEdit : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    double downloadMbps,uploadMbps;
    public string Name { get; set; } = "";
    public string Mode { get; set; } = "primary";
    public bool Metered { get; set; }
    public double LimitMbps { get; set; }
    public double DownloadMbps { get=>downloadMbps;set{downloadMbps=value;PropertyChanged?.Invoke(this,new(nameof(DownloadMbps)));} }
    public double UploadMbps { get=>uploadMbps;set{uploadMbps=value;PropertyChanged?.Invoke(this,new(nameof(UploadMbps)));} }
    public double MonthlyGB { get; set; }
    public int ResetDay { get; set; } = 1;
    public int NotifyPercent { get; set; } = 80;
    public AdapterConfig ToConfig() => new() { Mode = Mode, Metered = Metered, LimitMbps = LimitMbps, DownloadMbps=DownloadMbps,UploadMbps=UploadMbps,MonthlyGB = MonthlyGB, ResetDay = ResetDay, NotifyPercent = NotifyPercent };
}
public sealed record Choice(string Id, string Title);
