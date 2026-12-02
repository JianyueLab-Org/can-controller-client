using Avalonia.Controls;
using Avalonia.Input;

namespace RadarClient.Views.Windows;

/// <summary>仿 vatSys GenericConfirmationWindow：是 / 否（或确定）的模态确认框。</summary>
public partial class GenericConfirmationWindow : Window
{
    private bool _result;

    public GenericConfirmationWindow() : this("确认", "", true) { }

    public GenericConfirmationWindow(string title, string message, bool yesNo)
    {
        InitializeComponent();
        Title = titleBar.Title = title;
        messageLabel.Text = message;
        yesButton.IsVisible = noButton.IsVisible = yesNo;
        okayButton.IsVisible = !yesNo;
        yesButton.Click += (_, _) => { _result = true; Close(); };
        okayButton.Click += (_, _) => { _result = true; Close(); };
        noButton.Click += (_, _) => Close();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
    }

    /// <summary>vatSys GenericConfirmationWindow.Show：返回是否选“是 / 确定”。</summary>
    public static async Task<bool> Show(Window owner, string title, string message, bool yesNo = true)
    {
        var window = new GenericConfirmationWindow(title, message, yesNo);
        await window.ShowDialog(owner);
        return window._result;
    }
}
