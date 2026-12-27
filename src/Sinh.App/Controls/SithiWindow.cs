using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Shell;

namespace Sinh.App;

/// <summary>Keep the system move, resize and caption gestures on a non-layered WPF window.</summary>
public class SithiWindow : Window
{
    public bool HasSettings => this is MainWindow;

    protected SithiWindow()
    {
        SetResourceReference(StyleProperty, typeof(Window));
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 60,
            CornerRadius = new CornerRadius(14),
            GlassFrameThickness = new Thickness(0),
            UseAeroCaptionButtons = false
        });
        CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand, (_, _) => Close()));
        CommandBindings.Add(new CommandBinding(SystemCommands.MinimizeWindowCommand, (_, _) => SystemCommands.MinimizeWindow(this)));
        CommandBindings.Add(new CommandBinding(SystemCommands.MaximizeWindowCommand, (_, _) => SystemCommands.MaximizeWindow(this)));
        CommandBindings.Add(new CommandBinding(SystemCommands.RestoreWindowCommand, (_, _) => SystemCommands.RestoreWindow(this)));
    }
}

public sealed class WindowCaptionConverter : IValueConverter
{
    public object Convert(object value, Type type, object parameter, CultureInfo culture)
    {
        const string prefix = "SITHI — ";
        if (value is not string title || !title.StartsWith(prefix, StringComparison.Ordinal) || title.Length <= prefix.Length)
            return value;
        return char.ToUpper(title[prefix.Length], culture) + title[(prefix.Length + 1)..];
    }

    public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => Binding.DoNothing;
}
