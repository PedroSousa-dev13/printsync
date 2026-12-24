using System.Windows;
using System.Windows.Input;

namespace PrintSync.Views;

/// <summary>Small modal prompt used by the editor's text tool.</summary>
public partial class TextPromptWindow : Window
{
    public string EnteredText { get; private set; } = "";

    public TextPromptWindow()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            InputBox.Focus();
            InputBox.CaretIndex = InputBox.Text.Length;
        };
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        };
    }

    public TextPromptWindow(string heading, string subtitle, string confirmText, string initialText = "")
        : this()
    {
        Title = heading;
        PromptHeading.Text = heading;
        PromptSubtitle.Text = subtitle;
        PromptConfirmButton.Content = confirmText;
        InputBox.Text = initialText;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        string text = InputBox.Text.Trim();
        if (text.Length == 0)
        {
            DialogResult = false;
            return;
        }
        EnteredText = text;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
