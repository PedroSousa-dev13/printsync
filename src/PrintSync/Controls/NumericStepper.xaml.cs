using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace PrintSync.Controls;

/// <summary>Compact numeric stepper (- / validated TextBox / +) used by the editor properties bar.</summary>
public partial class NumericStepper : UserControl
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(NumericStepper),
        new FrameworkPropertyMetadata(4.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnValueChanged));

    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(
        nameof(Minimum), typeof(double), typeof(NumericStepper), new PropertyMetadata(1.0));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(NumericStepper), new PropertyMetadata(100.0));

    public static readonly DependencyProperty DecimalsProperty = DependencyProperty.Register(
        nameof(Decimals), typeof(int), typeof(NumericStepper), new PropertyMetadata(0, OnValueChanged));

    private bool _syncing;

    public NumericStepper()
    {
        InitializeComponent();
        ValueBox.Text = FormatValue(Value);
    }

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public double Minimum
    {
        get => (double)GetValue(MinimumProperty);
        set => SetValue(MinimumProperty, value);
    }

    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public int Decimals
    {
        get => (int)GetValue(DecimalsProperty);
        set => SetValue(DecimalsProperty, value);
    }

    public event Action<double>? ValueChanged;

    private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var self = (NumericStepper)d;
        self.SetInternal(self.Clamp((double)e.NewValue), raise: !self._syncing);
    }

    private double Clamp(double v)
    {
        if (!double.IsFinite(v)) v = Minimum;
        double min = Math.Min(Minimum, Maximum), max = Math.Max(Minimum, Maximum);
        double clamped = Math.Clamp(v, min, max);
        return Math.Round(clamped, Math.Clamp(Decimals, 0, 4));
    }

    private string FormatValue(double v) => Clamp(v).ToString("F" + Math.Clamp(Decimals, 0, 4), CultureInfo.CurrentCulture);

    private void SetInternal(double value, bool raise)
    {
        double clamped = Clamp(value);
        _syncing = true;
        try
        {
            if (Math.Abs(Value - clamped) > 1e-9) SetValue(ValueProperty, clamped);
            if (!ValueBox.IsFocused || !raise) ValueBox.Text = FormatValue(clamped);
        }
        finally { _syncing = false; }
        if (raise) ValueChanged?.Invoke(clamped);
    }

    private void CommitText()
    {
        string text = ValueBox.Text.Trim();
        bool ok = double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out double v)
            || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        if (ok) SetInternal(v, raise: true);
        else ValueBox.Text = FormatValue(Value);
    }

    private void Minus_Click(object sender, RoutedEventArgs e)
    {
        SetInternal(Value - Math.Max(1, Math.Pow(10, -Decimals)), raise: true);
        ValueBox.Text = FormatValue(Value);
    }

    private void Plus_Click(object sender, RoutedEventArgs e)
    {
        SetInternal(Value + Math.Max(1, Math.Pow(10, -Decimals)), raise: true);
        ValueBox.Text = FormatValue(Value);
    }

    private void ValueBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitText();
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            SetInternal(Value + 1, raise: true);
            ValueBox.Text = FormatValue(Value);
            e.Handled = true;
        }
        else if (e.Key == Key.Down)
        {
            SetInternal(Value - 1, raise: true);
            ValueBox.Text = FormatValue(Value);
            e.Handled = true;
        }
    }

    private void ValueBox_LostFocus(object sender, RoutedEventArgs e) => CommitText();
}
