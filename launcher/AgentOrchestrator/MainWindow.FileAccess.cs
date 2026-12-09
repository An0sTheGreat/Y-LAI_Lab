using System.Collections.Generic;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace AgentOrchestrator;

// The file access password (FileAccessLock.cs): Settings > Connections sets it on this PC; the web app trades it for a token
// (POST /api/files/unlock) and sends that as ?ft= on every file route, which FilesGate checks.
public partial class MainWindow
{
    private readonly FileAccessLock _fileLock = new();

    // Every /api/files/* route but state and unlock, and /api/pc/files and /api/pc/file: null when allowed, else the refusal.
    private (int, object)? FilesGate(IReadOnlyDictionary<string, string> query) =>
        !_settings.FullAccess ? (403, new { error = "FullAccessOff" })
        : _settings.FilePasswordHash is null ? (409, new { error = "NoPassword" })
        : !_fileLock.Check(query.GetValueOrDefault("ft"), DateTime.UtcNow) ? (401, new { error = "Locked" })
        : null;

    private object WebFilesState() => new { passwordSet = _settings.FilePasswordHash is not null, fullAccess = _settings.FullAccess };

    // Off the UI thread: PBKDF2 takes a moment.
    private (int, object) WebFilesUnlock(JsonElement body)
    {
        var (hash, salt) = (_settings.FilePasswordHash, _settings.FilePasswordSalt);
        if (hash is null || salt is null)
            return (409, new { error = "NoPassword" });
        if (_fileLock.Unlock(WebField(body, "password"), hash, salt, DateTime.UtcNow, out var retryAfter) is { } token)
            return (200, new { token });
        if (retryAfter > TimeSpan.Zero)
            return (429, new { error = "TooMany", retryAfter = (int)Math.Ceiling(retryAfter.TotalSeconds) });
        var wrong = _fileLock.Wrong;
        Dispatcher.BeginInvoke(() => Log($"Files: wrong file access password ({wrong} in a row)"));
        return (401, new { error = "WrongPassword" });
    }

    // Settings > Connections: set, change (password) or remove (null). Every token dies. False (rolled back, a toast) when
    // settings.json could not be written.
    private bool SetFilePassword(string? password)
    {
        var before = (_settings.FilePasswordHash, _settings.FilePasswordSalt);
        (_settings.FilePasswordHash, _settings.FilePasswordSalt) = password is null ? (null, null) : FileAccessLock.HashPassword(password);
        _fileLock.Reset();
        var saved = _settings.TrySave();
        if (!saved)
        {
            (_settings.FilePasswordHash, _settings.FilePasswordSalt) = before;
            Toast(_switchUnfinished ?? (_settings.Frozen ? "Restart the app first" : "Could not save: settings.json could not be written"), "#FF667A");
        }
        RefreshFilePassword();
        return saved;
    }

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
