using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using AFKPrivacyProtection.Services;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace AFKPrivacyProtection.Views;

public enum PinDialogMode
{
    /// <summary>Primer arranque: pide PIN + confirmación; persiste vía SecurityService.</summary>
    Setup,
    /// <summary>Modo desbloqueo: pide PIN; devuelve true si verifica correctamente.</summary>
    Unlock
}

public partial class PinDialog : Window
{
    private static readonly Regex DigitsOnly = new(@"^\d+$", RegexOptions.Compiled);
    private const int PinLength = 4;

    private readonly SecurityService _security;
    private readonly PinDialogMode   _mode;

    /// <summary>PIN aceptado (solo válido cuando <see cref="DialogResult"/> = true).</summary>
    public string AcceptedPin { get; private set; } = string.Empty;

    public PinDialog(SecurityService security, PinDialogMode mode, Window? owner = null)
    {
        InitializeComponent();
        _security = security ?? throw new ArgumentNullException(nameof(security));
        _mode     = mode;
        Owner     = owner;

        ConfigureMode();

        Loaded += (_, _) => PinBox.Focus();
    }

    private void ConfigureMode()
    {
        if (_mode == PinDialogMode.Setup)
        {
            HeaderText.Text   = "Set your PIN";
            SubtitleText.Text = $"{PinLength}-digit numeric. Used to unlock AFK protection.";
            ConfirmGroup.Visibility = Visibility.Visible;
        }
        else
        {
            HeaderText.Text   = "Enter PIN to unlock";
            SubtitleText.Text = "Disable AFK Privacy Protection.";
            ConfirmGroup.Visibility = Visibility.Collapsed;
        }
    }

    // ----------------------------------------------------------------
    //  Filtrado de input: solo dígitos
    // ----------------------------------------------------------------

    private void OnPinPreviewInput(object sender, TextCompositionEventArgs e)
    {
        e.Handled = !DigitsOnly.IsMatch(e.Text);
    }

    private void OnPinChanged(object sender, RoutedEventArgs e)
    {
        // Si llenamos el campo principal y NO estamos en modo Setup,
        // intentamos auto-submit al alcanzar la longitud.
        if (_mode == PinDialogMode.Unlock && PinBox.Password.Length == PinLength)
            TrySubmit();
    }

    private void OnAnyKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            TrySubmit();
            e.Handled = true;
        }
    }

    // ----------------------------------------------------------------
    //  Confirmación
    // ----------------------------------------------------------------

    private void OnOkClicked(object sender, RoutedEventArgs e) => TrySubmit();

    private void OnCancelClicked(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void TrySubmit()
    {
        string pin = PinBox.Password;

        if (pin.Length != PinLength || !DigitsOnly.IsMatch(pin))
        {
            ShowError($"PIN must be exactly {PinLength} digits.");
            return;
        }

        if (_mode == PinDialogMode.Setup)
        {
            string confirm = ConfirmBox.Password;
            if (pin != confirm)
            {
                ShowError("PINs do not match.");
                ConfirmBox.Clear();
                ConfirmBox.Focus();
                return;
            }

            _security.SetPin(pin);
            AcceptedPin   = pin;
            DialogResult  = true;
            Close();
            return;
        }

        // Modo Unlock
        var result = _security.Verify(pin);
        switch (result)
        {
            case PinVerificationResult.Ok:
                AcceptedPin   = pin;
                DialogResult  = true;
                Close();
                break;

            case PinVerificationResult.Wrong:
                ShowError("Incorrect PIN.");
                PinBox.Clear();
                PinBox.Focus();
                break;

            case PinVerificationResult.LockedOut:
                int s = _security.LockoutRemainingSeconds();
                ShowError($"Too many attempts. Locked for {s}s.");
                PinBox.Clear();
                break;
        }
    }

    private void ShowError(string msg)
    {
        StatusText.Text = msg;
    }
}
