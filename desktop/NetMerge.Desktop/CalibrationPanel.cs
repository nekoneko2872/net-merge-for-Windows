using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NetMerge.Desktop;

public sealed class CalibrationStatus
{
    public bool Running {get;set;}
    public string Adapter {get;set;}="";
    public string Phase {get;set;}="";
    public long Bytes {get;set;}
    public long MaximumBytes {get;set;}
    public List<CalibrationResult> Results {get;set;}=new();
}
public sealed class CalibrationResult
{
    public string Name {get;set;}="";
    public double DownloadMbps {get;set;}
    public double UploadMbps {get;set;}
    public bool Saved {get;set;}
    public string Error {get;set;}="";
}
public sealed class CalibrationPanel : GlassSurface
{
    readonly Dictionary<string,CheckBox> choices=new();
    readonly Button start=new(){Content="測定して基準速度に反映"};
    readonly Button cancel=new(){Content="キャンセル",Visibility=Visibility.Collapsed};
    readonly Button skip=new(){Content="今はしない"};
    readonly BusyIndicator busy=new();
    readonly TextBlock budget=new(){TextWrapping=TextWrapping.Wrap,FontSize=13,Margin=new Thickness(0,7,0,12)};
    readonly TextBlock results=new(){TextWrapping=TextWrapping.Wrap,FontSize=14,Margin=new Thickness(0,12,0,0)};
    readonly ProgressBar progress=new(){Height=4,Minimum=0,Maximum=1,Visibility=Visibility.Collapsed,Margin=new Thickness(0,12,0,0)};
    readonly bool available;
    bool running,submitting;
    public CalibrationPanel(IEnumerable<LinkStatus> links,Config settings,bool first,bool canMeasure,Func<string[],Task> measure,Func<Task> stop,Func<Task> dismiss)
    {
        available=canMeasure;Padding=new Thickness(20);Margin=new Thickness(0,0,0,18);
        var body=new StackPanel();Child=body;
        body.Children.Add(new TextBlock{Text=first?"基準速度を測定しますか？":"基準速度の測定",FontSize=17,FontWeight=FontWeights.SemiBold});
        foreach(var link in links)
        {
            var cfg=settings.Adapters.GetValueOrDefault(link.Name)??new AdapterConfig();
            var choice=new CheckBox{Content=link.Name+(cfg.Metered?"（従量制）":""),IsChecked=!cfg.Metered&&cfg.Mode!="excluded",IsEnabled=cfg.Mode!="excluded",Tag=cfg.Mode!="excluded",Margin=new Thickness(0,6,0,0)};
            choices[link.Name]=choice;choice.Click+=(s,e)=>UpdateBudget();body.Children.Add(choice);
        }
        body.Children.Add(budget);
        var actions=new WrapPanel();start.Tag="primary";start.Margin=new Thickness(0,0,10,0);actions.Children.Add(start);actions.Children.Add(cancel);
        if(first){skip.Margin=new Thickness(10,0,0,0);actions.Children.Add(skip);}
        body.Children.Add(actions);busy.Margin=new Thickness(0,12,0,0);body.Children.Add(busy);body.Children.Add(progress);body.Children.Add(results);
        start.Click+=async(s,e)=>await Invoke(async()=>await measure(choices.Where(x=>x.Value.IsChecked==true).Select(x=>x.Key).ToArray()));
        cancel.Click+=async(s,e)=>await Invoke(stop);
        skip.Click+=async(s,e)=>await Invoke(async()=>{await dismiss();Visibility=Visibility.Collapsed;});
        UpdateBudget();
    }
    async Task Invoke(Func<Task> action)
    {
        if(submitting)return;submitting=true;UpdateEnabled();
        try{await action();}catch(Exception error){results.Text=error.Message;}
        finally{submitting=false;UpdateEnabled();}
    }
    void UpdateBudget()
    {
        int count=choices.Values.Count(x=>x.IsChecked==true);
        budget.Text=$"測定先：Cloudflare · 最大約{80*count:N0} MB（{count}回線）\n通信のオーバーヘッドが別途発生します。従量制の回線は必要な場合だけ選択してください。";
        if(!available)budget.Text="確認モードでは測定できません。通常起動してください。";
        UpdateEnabled();
    }
    void UpdateEnabled()
    {
        start.IsEnabled=available&&!running&&!submitting&&choices.Values.Any(x=>x.IsChecked==true);
        skip.IsEnabled=!running&&!submitting;cancel.IsEnabled=!submitting;
        foreach(var choice in choices.Values)choice.IsEnabled=!running&&!submitting&&(bool)choice.Tag;
    }
    public void Update(CalibrationStatus status)
    {
        running=status.Running;cancel.Visibility=running?Visibility.Visible:Visibility.Collapsed;
        string phase=status.Phase switch{"download"=>"ダウンロードを測定中…","upload"=>"アップロードを測定中…",_=>"準備中…"};
        busy.SetBusy(running,status.Adapter+" · "+phase);
        progress.Visibility=running?Visibility.Visible:Visibility.Collapsed;
        progress.Value=status.MaximumBytes>0?Math.Min(1,(double)status.Bytes/status.MaximumBytes):0;
        results.Text=string.Join("\n",status.Results.Select(x=>x.Saved?$"{x.Name}：下り {x.DownloadMbps:N1} / 上り {x.UploadMbps:N1} Mbps · 保存済み":$"{x.Name}：{x.Error}"));
        if(status.Phase=="cancelled"&&status.Results.Count==0)results.Text="測定をキャンセルしました。基準速度は変更していません。";
        UpdateEnabled();
    }
}
