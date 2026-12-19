using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using NetMerge.Desktop;

static class Program
{
    static int checks;
    [STAThread] static void Main()
    {
        var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
        var theme=new ResourceDictionary {Source=new Uri("/NetMerge.Desktop;component/GlassTheme.xaml",UriKind.Relative)};
        app.Resources.MergedDictionaries.Add(theme);
        var host=new StackPanel();
        var window=new Window {Content=host}; // Templates are measured without showing a window.
        var nav=new Button {Content=new TextBlock {Text="Navigation"},Style=(Style)theme["NavigationButton"]};host.Children.Add(nav);
        window.Measure(new Size(800,600));window.Arrange(new Rect(0,0,800,600));nav.ApplyTemplate();
        Assert(((SolidColorBrush)nav.Foreground).Color==(Color)ColorConverter.ConvertFromString("#172B49"),"normal navigation text must be dark");
        Contrast(nav.Foreground,(Brush)theme["ControlHoverBrush"],"nonselected hover");
        Contrast(nav.Foreground,(Brush)theme["ControlPressedBrush"],"nonselected pressed");
        nav.Tag="selected";nav.UpdateLayout();
        Assert(((SolidColorBrush)nav.Foreground).Color==Colors.White,"selected navigation text must be white");
        var chrome=(Border)nav.Template.FindName("Chrome",nav);
        Contrast(nav.Foreground,chrome.Background,"selected navigation");
        var child=(TextBlock)nav.Content;Assert(child.Foreground==nav.Foreground,"navigation label must inherit selected foreground");
        nav.Tag=null;nav.UpdateLayout();Contrast(nav.Foreground,(Brush)theme["ControlHoverBrush"],"leaving selected state");
        var primary=new Button {Tag="primary",Content="Start"};host.Children.Add(primary);primary.ApplyTemplate();
        Contrast(primary.Foreground,((Border)primary.Template.FindName("Chrome",primary)).Background,"primary action");
        primary.IsEnabled=false;primary.UpdateLayout();Contrast(primary.Foreground,((Border)primary.Template.FindName("Chrome",primary)).Background,"disabled action",3);
        var combo=new ComboBox {ItemsSource=new[]{new Choice("auto","Automatic"),new Choice("on","Enabled")},DisplayMemberPath="Title",SelectedValuePath="Id",SelectedValue="auto"};host.Children.Add(combo);combo.ApplyTemplate();Assert(combo.Template.FindName("PART_Popup",combo)!=null,"combo popup must remain available");Assert(combo.SelectedValue as string=="auto","combo selection must remain functional");
        Assert(new Owner {Executable=@"C:\Tools\example.exe",PID=42}.DisplayName.Contains("example.exe"),"application list must show a readable filename");
        var surface=new GlassSurface {NavigationMaterial=true};
        GlassMaterial.SetIsTranslucent(surface,true);
        var material=(LinearGradientBrush)surface.Background;
        Assert(material.GradientStops.All(stop=>stop.Color.A<200),"glass surfaces must expose the backdrop");
        foreach(var desktop in new[]{Colors.Black,Colors.White,Color.FromRgb(25,58,110),Color.FromRgb(150,40,85)})
        {
            var wash=Composite(Color.FromArgb(136,241,248,255),desktop);
            foreach(var stop in material.GradientStops)
                Contrast((Brush)theme["MutedBrush"],new SolidColorBrush(Composite(stop.Color,wash)),"glass secondary text");
        }
        GlassMaterial.SetIsTranslucent(surface,false);
        Assert(((LinearGradientBrush)surface.Background).GradientStops.All(stop=>stop.Color.A>=229),"reduced transparency must use dense surfaces");
        var parent=new Border {Child=surface};GlassMaterial.SetIsTranslucent(parent,true);
        surface.ClearValue(GlassMaterial.IsTranslucentProperty);
        Assert(GlassMaterial.GetIsTranslucent(surface),"glass preference must reach nested surfaces");
        var spinner=new BusyIndicator();spinner.SetBusy(true,"接続しています…");Assert(spinner.Visibility==Visibility.Visible,"loading indicator must be visible during work");spinner.SetBusy(false,"");Assert(spinner.Visibility==Visibility.Collapsed,"loading indicator must disappear after work");
        CheckScrollHandoff(host,window);
        var adapter=new AdapterEdit();int notices=0;adapter.PropertyChanged+=(s,e)=>notices++;adapter.DownloadMbps=60;adapter.UploadMbps=10;Assert(notices==2,"completed calibration must update displayed reference values");
        var rule=new AppRule{Executable="example.exe",SavedExecutable="original.exe"};Assert(!System.Text.Json.JsonSerializer.Serialize(rule).Contains("original.exe"),"editor identity must not leak into engine settings");
        var status=new Status{Mode="merging",Links=new(){new LinkStatus{State="up",Mode="primary"}}};Assert(status.ConnectionLabel.Contains("1回線"),"one adapter must not be described as multiple links");status.Links.Add(new LinkStatus{State="up",Mode="backup"});Assert(status.ConnectionLabel.Contains("1回線"),"standby adapter must not inflate participating link count");status.Links[1].Mode="primary";Assert(status.ConnectionLabel.Contains("2回線"),"two primary adapters must show their count");
        Console.WriteLine($"PASS: {checks} desktop contrast and control checks");
        window.Close();app.Shutdown();
    }
    static void Assert(bool condition,string message){checks++;if(!condition)throw new Exception(message);}
    static void Contrast(Brush fg,Brush bg,string state,double minimum=4.5)
    {
        var ink=((SolidColorBrush)fg).Color;
        var colors=bg is GradientBrush gradient?gradient.GradientStops.Select(s=>s.Color).ToArray():new[]{((SolidColorBrush)bg).Color};
        foreach(var color in colors){double a=Luminance(ink),b=Luminance(color);double ratio=(Math.Max(a,b)+.05)/(Math.Min(a,b)+.05);Assert(ratio>=minimum,$"{state}: {ratio:F2}:1 is below {minimum}:1");Console.WriteLine($"{state}: {ratio:F2}:1");}
    }
    static double Luminance(Color c){double Channel(byte n){double s=n/255.0;return s<=.04045?s/12.92:Math.Pow((s+.055)/1.055,2.4);}return .2126*Channel(c.R)+.7152*Channel(c.G)+.0722*Channel(c.B);}
    static Color Composite(Color front,Color back){double a=front.A/255.0;return Color.FromRgb((byte)Math.Round(front.R*a+back.R*(1-a)),(byte)Math.Round(front.G*a+back.G*(1-a)),(byte)Math.Round(front.B*a+back.B*(1-a)));}
    static void CheckScrollHandoff(StackPanel host,Window window)
    {
        var table=new DataGrid{AutoGenerateColumns=true,CanUserAddRows=false,Height=90,ItemsSource=new[]{new Choice("a","A"),new Choice("b","B")}};
        var body=new StackPanel();body.Children.Add(table);body.Children.Add(new Border{Height=600});
        var page=new PageScrollViewer{Content=body,Height=180};
        page.ApplyTemplate();table.ApplyTemplate();page.Measure(new Size(800,180));page.Arrange(new Rect(0,0,800,180));page.UpdateLayout();
        var wheel=new MouseWheelEventArgs(Mouse.PrimaryDevice,Environment.TickCount,-120){RoutedEvent=Mouse.PreviewMouseWheelEvent};
        table.RaiseEvent(wheel);page.UpdateLayout();
        Assert(wheel.Handled&&page.VerticalOffset>0,"a short table must hand the wheel to the page");
        var rows=Enumerable.Range(0,100).Select(i=>new Choice(i.ToString(),i.ToString())).ToArray();table.ItemsSource=rows;page.UpdateLayout();
        var inner=FindChild<ScrollViewer>(table)??throw new Exception("table scroll viewer missing");
        inner.ScrollToEnd();page.UpdateLayout();double before=page.VerticalOffset;
        wheel=new MouseWheelEventArgs(Mouse.PrimaryDevice,Environment.TickCount,-120){RoutedEvent=Mouse.PreviewMouseWheelEvent};table.RaiseEvent(wheel);page.UpdateLayout();
        Assert(wheel.Handled&&page.VerticalOffset>before,"the edge of a long table must hand the wheel to the page");
    }
    static T? FindChild<T>(DependencyObject parent) where T:DependencyObject
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++){var child=VisualTreeHelper.GetChild(parent,i);if(child is T result)return result;if(FindChild<T>(child) is T nested)return nested;}return null;
    }
}
