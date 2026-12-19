using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace NetMerge.Desktop;

public sealed class BusyIndicator : StackPanel
{
    readonly RotateTransform rotation=new();
    readonly TextBlock label=new(){FontSize=13,VerticalAlignment=VerticalAlignment.Center};
    public BusyIndicator()
    {
        Orientation=Orientation.Horizontal;VerticalAlignment=VerticalAlignment.Center;
        var circle=new Grid{Width=20,Height=20,Margin=new Thickness(0,0,9,0)};
        var color=new SolidColorBrush(Color.FromRgb(36,92,200));
        circle.Children.Add(new Ellipse{Stroke=color,StrokeThickness=2,Opacity=.18});
        circle.Children.Add(new Path{Data=Geometry.Parse("M 10,1 A 9,9 0 0 1 19,10"),Stroke=color,StrokeThickness=2,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,RenderTransform=rotation,RenderTransformOrigin=new Point(.5,.5)});
        Children.Add(circle);Children.Add(label);Visibility=Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(label,AutomationLiveSetting.Polite);
    }
    public void SetBusy(bool busy,string message)
    {
        label.Text=message;AutomationProperties.SetName(this,message);
        Visibility=busy?Visibility.Visible:Visibility.Collapsed;
        rotation.BeginAnimation(RotateTransform.AngleProperty,null);
        if(busy&&SystemParameters.ClientAreaAnimation)
            rotation.BeginAnimation(RotateTransform.AngleProperty,new DoubleAnimation(0,360,TimeSpan.FromSeconds(.9)){RepeatBehavior=RepeatBehavior.Forever});
    }
}
