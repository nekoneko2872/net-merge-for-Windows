using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NetMerge.Desktop;

public sealed partial class MainWindow
{
    readonly List<WeakReference<CalibrationPanel>> calibrationPanels=new();
    CalibrationStatus calibrationStatus=new();
    CalibrationPanel CalibrationCard(bool first)
    {
        var panel=new CalibrationPanel(current.Links,settings,first,!inspect&&current.CalibrationAvailable,async names=>
        {
            await engine.Post("/api/calibration",new{adapters=names});
            settings=await engine.Get<Config>("/api/settings");
            await RefreshCalibration();
        },async()=>{await engine.Post("/api/calibration/cancel",new{});await RefreshCalibration();},async()=>
        {
            var candidate=await engine.Get<Config>("/api/settings");candidate.CalibrationPrompted=true;
            await engine.Put("/api/settings",candidate);settings=candidate;
        });
        panel.Update(calibrationStatus);calibrationPanels.Add(new WeakReference<CalibrationPanel>(panel));return panel;
    }
    async Task RefreshCalibration()
    {
        var next=await engine.Get<CalibrationStatus>("/api/calibration");
        if(next.Results.Count(x=>x.Saved)>calibrationStatus.Results.Count(x=>x.Saved))
        {
            settings=await engine.Get<Config>("/api/settings");
            if(adapterRows!=null)foreach(var row in adapterRows)
            {
                if(settings.Adapters.TryGetValue(row.Name,out var config)) {row.DownloadMbps=config.DownloadMbps;row.UploadMbps=config.UploadMbps;}
            }
        }
        calibrationStatus=next;
        foreach(var weak in calibrationPanels.ToArray())
        {
            if(weak.TryGetTarget(out var panel))panel.Update(next);else calibrationPanels.Remove(weak);
        }
    }
}
