using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PrintSync.Services;

namespace PrintSync.Controls;

/// <summary>
/// Press-to-capture hotkey TextBox. Never accepts typed characters directly: the user presses
/// the desired key combination (including Alt combinations delivered as Key.System).
/// Esc reverts to the value it had on focus; Backspace/Delete clear the hotkey (empty = disabled
/// for optional extra hotkeys). Bound as a TextBox for full compatibility with existing settings code.
/// </summary>
public class HotkeyCaptureBox : TextBox
{
    private string _textOnFocus = "";
    private DispatcherTimer? _flashTimer;
    private Brush? _normalBorderBrush;

    static HotkeyCaptureBox()
    {
        // Inherit the themed implicit TextBox style instead of the default unthemed system TextBox style.
        DefaultStyleKeyProperty.OverrideMetadata(typeof(HotkeyCaptureBox), new FrameworkPropertyMetadata(typeof(TextBox)));
    }

    public HotkeyCaptureBox()
    {
        IsReadOnly = true;
        TextWrapping = System.Windows.TextWrapping.NoWrap;
        _flashTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _flashTimer.Tick += (_, _) => { _flashTimer.Stop(); ResetBorder(); };
        GotKeyboardFocus += (_, _) => _textOnFocus = Text;
        LostKeyboardFocus += (_, _) => ResetBorder();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        int vk = KeyInterop.VirtualKeyFromKey(e.Key == Key.System ? e.SystemKey : e.Key);
        // Alt chords are delivered with e.Key == Key.System; ensure the Alt bit is present.
        uint modifiers = HotkeyCaptureLogic.EffectiveModifiers(
            e.Key == Key.System, HotkeyCaptureLogic.ModifiersFromWpf(Keyboard.Modifiers));

        e.Handled = true;

        if (HotkeyCaptureLogic.IsEscapeCancel(vk, modifiers))
        {
            Text = _textOnFocus;
            MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            return;
        }

        if (HotkeyCaptureLogic.IsClearKey(vk, modifiers))
        {
            Text = "";
            return;
        }

        HotkeyBinding? candidate = HotkeyCaptureLogic.BuildBinding(vk, modifiers);
        if (candidate is null) return; // pure modifier press: wait for the main key

        if (candidate.Value.IsValid)
        {
            Text = candidate.Value.ToString();
            ResetBorder();
        }
        else
        {
            FlashInvalidBorder();
        }
    }

    private void FlashInvalidBorder()
    {
        _normalBorderBrush ??= BorderBrush;
        BorderBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0x5C, 0x5C));
        _flashTimer?.Stop();
        _flashTimer?.Start();
    }

    private void ResetBorder()
    {
        if (_normalBorderBrush is null)
            ClearValue(BorderBrushProperty);
        else
            BorderBrush = _normalBorderBrush;
    }
}
