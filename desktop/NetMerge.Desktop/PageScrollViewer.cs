using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace NetMerge.Desktop;

// Let tables consume the wheel only while their own viewport can move. Small
// tables and the edges of long tables hand scrolling back to the page.
public sealed class PageScrollViewer : ScrollViewer
{
    public PageScrollViewer()
    {
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled;
        PanningMode=PanningMode.VerticalFirst;
        Padding=new Thickness(0,0,16,0);
    }
    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        var origin=e.OriginalSource as DependencyObject;
        var table=Ancestor<DataGrid>(origin);
        var choice=Ancestor<ComboBox>(origin);
        bool pass=choice!=null&&!choice.IsDropDownOpen;
        if(table!=null)
        {
            var inner=Descendant<ScrollViewer>(table);
            pass=inner==null||inner.ScrollableHeight<=0||e.Delta>0&&inner.VerticalOffset<=0||e.Delta<0&&inner.VerticalOffset>=inner.ScrollableHeight;
        }
        if(pass)
        {
            double lines=SystemParameters.WheelScrollLines;
            double distance=lines<0?ViewportHeight:Math.Max(1,lines)*22;
            ScrollToVerticalOffset(VerticalOffset-e.Delta/120.0*distance);
            e.Handled=true;
        }
        base.OnPreviewMouseWheel(e);
    }
    static T? Ancestor<T>(DependencyObject? node) where T:DependencyObject
    {
        while(node!=null)
        {
            if(node is T match)return match;
            node=node is Visual?VisualTreeHelper.GetParent(node):LogicalTreeHelper.GetParent(node);
        }
        return null;
    }
    static T? Descendant<T>(DependencyObject node) where T:DependencyObject
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
        {
            var child=VisualTreeHelper.GetChild(node,i);
            if(child is T match)return match;
            if(Descendant<T>(child) is T nested)return nested;
        }
        return null;
    }
}
