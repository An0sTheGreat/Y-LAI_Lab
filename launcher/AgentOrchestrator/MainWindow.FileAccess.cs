using System.Collections.Generic;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace AgentOrchestrator;

// The web app lock (FileAccessLock.cs): Settings sets a password and/or a PIN on this PC, and the switch (WebLock). While it is on,
// WebLockGate asks every web app route but a few for the token POST /api/unlock trades a secret for, sent as ?ft=.
public partial class MainWindow
{
    private readonly FileAccessLock _fileLock = new();

    private IEnumerable<(string?, string?)> LockSecrets() => [(_settings.FilePasswordHash, _settings.FilePasswordSalt), (_settings.PinHash, _settings.PinSalt)];
    private bool LockSecretSet => _settings.FilePasswordHash is not null || _settings.PinHash is not null;

    // Before the WebApi switch: null when allowed, else the refusal. Open with the lock on: what the sign-in screen needs
    // (/api/hello, /api/lock/state, /api/unlock, /api/profile/picture). Static assets never reach WebApi; the PC-to-PC routes
    // (/share/*, /images/*, /v1/*, /system/stats) are on other listeners.
    private (int, object)? WebLockGate(string method, string path, IReadOnlyDictionary<string, string> query) =>
        !_settings.WebLock || (method, path) is ("GET", "/api/hello" or "/api/lock/state" or "/api/profile/picture") or ("POST", "/api/unlock") ? null
        : !LockSecretSet ? (409, new { error = "NoPassword" })
        : !_fileLock.Check(query.GetValueOrDefault("ft"), DateTime.UtcNow) ? (401, new { error = "Locked" })
        : null;

    // Every /api/files/* route, and /api/pc/files and /api/pc/file: null when allowed, else the refusal.
    private (int, object)? FilesGate() => !_settings.FullAccess ? (403, new { error = "FullAccessOff" }) : null;

    private object WebLockState() => new
    {
        locked = _settings.WebLock, passwordSet = LockSecretSet, pin = _settings.PinHash is not null, password = _settings.FilePasswordHash is not null,
        name = ProfileName, pcName = Environment.MachineName,
    };

    // Off the UI thread: PBKDF2 takes a moment.
    private (int, object) WebUnlock(JsonElement body)
    {
        if (!LockSecretSet)
            return (409, new { error = "NoPassword" });
        if (_fileLock.Unlock(WebField(body, "password"), LockSecrets, DateTime.UtcNow, out var retryAfter, out var wrong) is { } token)
            return (200, new { token });
        if (retryAfter > TimeSpan.Zero)
            return (429, new { error = "TooMany", retryAfter = (int)Math.Ceiling(retryAfter.TotalSeconds) });
        if (wrong > 0)
            Dispatcher.BeginInvoke(() => Log($"Web app: wrong password or PIN ({wrong} in a row)"));
        return (401, new { error = "WrongPassword" });
    }

    // Settings: set, change (password) or remove (null). Every token dies. False (a toast) when refused: removing the last
    // secret while the lock is on; or rolled back when settings.json could not be written.
    private bool SetFilePassword(string? password) => SetLockSecret(pin: false, password is null ? null : FileAccessLock.HashPassword(password));

    // The PIN: 4-8 digits, anything else refused (a toast).
    private bool SetPin(string? pin)
    {
        var hashed = pin is null ? null : FileAccessLock.HashPin(pin);
        if (pin is not null && hashed is null)
        {
            Toast("A PIN is 4 to 8 digits", "#FF667A");
            return false;
        }
        return SetLockSecret(pin: true, hashed);
    }

    private bool SetLockSecret(bool pin, (string Hash, string Salt)? value)
    {
        if (value is null && _settings.WebLock && (pin ? _settings.FilePasswordHash : _settings.PinHash) is null)
        {
            Toast("Turn off the web app lock first", "#FF667A");
            return false;
        }
        var before = (_settings.FilePasswordHash, _settings.FilePasswordSalt, _settings.PinHash, _settings.PinSalt);
        if (pin)
            (_settings.PinHash, _settings.PinSalt) = (value?.Hash, value?.Salt);
        else
            (_settings.FilePasswordHash, _settings.FilePasswordSalt) = (value?.Hash, value?.Salt);
        _fileLock.Reset();
        var saved = _settings.TrySave();
        if (!saved)
        {
            (_settings.FilePasswordHash, _settings.FilePasswordSalt, _settings.PinHash, _settings.PinSalt) = before;
            ToastUnsaved();
        }
        RefreshFilePassword();
        return saved;
    }

    // The switch: on needs a password or a PIN. Every token dies either way.
    private bool SetWebLock(bool on)
    {
        if (on && !LockSecretSet)
        {
            Toast("Set a password or a PIN first", "#FF667A");
            return false;
        }
        var before = _settings.WebLock;
        _settings.WebLock = on;
        _fileLock.Reset();
        if (_settings.TrySave())
            return true;
        _settings.WebLock = before;
        ToastUnsaved();
        return false;
    }

    private void ToastUnsaved() =>
        Toast(_switchUnfinished ?? (_settings.Frozen ? "Restart the app first" : "Could not save: settings.json could not be written"), "#FF667A");

    private void RefreshFilePassword()
    {
        var set = _settings.FilePasswordHash is not null;
        FilePasswordButton.Content = set ? "Change…" : "Set…";
        FilePasswordRemoveButton.Visibility = set ? Visibility.Visible : Visibility.Collapsed;
    }

    private void FilePasswordRemove_Click(object sender, RoutedEventArgs e) => SetFilePassword(null);

    // A small dialog: the password twice; refuses an empty one and a mismatch.
    private void FilePassword_Click(object sender, RoutedEventArgs e)
    {
        var first = new PasswordBox { Margin = new Thickness(0, 6, 0, 0) };
        var again = new PasswordBox { Margin = new Thickness(0, 6, 0, 0) };
        var error = new TextBlock { Foreground = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFrom("#FF667A")!, Margin = new Thickness(0, 10, 0, 0),
            TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        DialogShell? dialog = null;
        var ok = new Button { Content = "Save", Style = (Style)FindResource("PrimaryButton"), Padding = new Thickness(14, 5, 14, 5), IsDefault = true };
        ok.Click += (_, _) =>
        {
            error.Text = first.Password.Length == 0 ? "Type a password." : first.Password != again.Password ? "The passwords don't match." : "";
            error.Visibility = error.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (error.Text.Length == 0 && SetFilePassword(first.Password))
                dialog!.Close();
        };
        var cancel = new Button { Content = "Cancel", Style = (Style)FindResource("GhostButton"), Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        cancel.Click += (_, _) => dialog!.Close();
        var panel = new StackPanel { MinWidth = 320, MaxWidth = 460 };
        panel.Children.Add(new TextBlock { Text = "Password" });
        panel.Children.Add(first);
        panel.Children.Add(new TextBlock { Text = "Confirm password", Margin = new Thickness(0, 12, 0, 0) });
        panel.Children.Add(again);
        panel.Children.Add(error);
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0), Children = { cancel, ok } });
        dialog = new DialogShell(this, "File access password", panel);
        dialog.Loaded += (_, _) => first.Focus();
        dialog.ShowDialog();
    }
}
