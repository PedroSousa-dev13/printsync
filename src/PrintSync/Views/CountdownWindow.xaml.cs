using System.Windows;

namespace PrintSync.Views;

/// <summary>Small topmost countdown shown before a delayed capture (non-interactive).</summary>
public partial class CountdownWindow : Window
{
    public CountdownWindow(int seconds)
    {
        InitializeComponent();
        NumberText.Text = seconds.ToString();
    }

    public void SetSeconds(int seconds) => NumberText.Text = seconds.ToString();

    public static async Task RunAsync(int seconds)
    {
        if (seconds <= 0) return;
        var window = new CountdownWindow(seconds);
        window.Show();
        try
        {
            for (int remaining = seconds; remaining >= 1; remaining--)
            {
                window.SetSeconds(remaining);
                await Task.Delay(1000);
            }
        }
        finally
        {
            window.Close();
        }
    }
}
