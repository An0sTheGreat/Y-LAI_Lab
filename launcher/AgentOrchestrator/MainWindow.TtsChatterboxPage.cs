using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace AgentOrchestrator;

// The Text to Speech tab's Voices panel, Chatterbox view: the install row (status, Install/Retry/Cancel, Uninstall after Choose) and
// the voices (play, inline Rename, Delete after Choose, Default built in), all through cb.* (MainWindow.TtsChatterboxBridge.cs).
// The Add a voice sources and the clip editor are still to come (Task 3, second half).
public partial class MainWindow
{
    private TextBlock _cStatus = null!, _cErr = null!, _cHint = null!, _cListErr = null!;
    private StackPanel _cActs = null!, _cSection = null!, _cList = null!;
    private JsonElement _cState, _cVoices;
    private string _cKey = "", _cRenaming = "";
    private bool _cBusy;

    private void BuildTtsChatterbox(Panel p)
    {
        p.Children.Add(TtsHeading("Chatterbox"));
        var card = TtsCard();
        var name = TtsText("Chatterbox Turbo (lively voices, GPU)", 13.5);
        name.FontWeight = FontWeights.SemiBold;
        _cStatus = TtsText("", 12, muted: true);
        _cActs = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(_cActs, Dock.Right);
        card.Child = new DockPanel { Children = { _cActs, new StackPanel { Children = { name, _cStatus } } } };
        p.Children.Add(card);
        p.Children.Add(_cErr = TtsError());
        p.Children.Add(TtsHeading("Chatterbox voices"));
        p.Children.Add(_cHint = TtsText("Install Chatterbox above to make lively voices from a short recording. Until then a Chatterbox voice reads with its Kokoro stand-in.", 12.5, muted: true));
        p.Children.Add(_cSection = new StackPanel { Visibility = Visibility.Collapsed });
        _cSection.Children.Add(TtsText("A voice from 5 to 20 seconds of someone speaking clearly. Chatterbox reads with it; its Kokoro stand-in reads when Chatterbox can't.", 12.5, muted: true));
        _cSection.Children.Add(TtsText("Use voices you have the right to copy (your own, with permission, public domain)", 12.5, muted: true));
        card = TtsCard();
        card.Child = _cList = new StackPanel();
        _cSection.Children.Add(card);
        _cSection.Children.Add(_cListErr = TtsError());
    }

    private async Task TtsLoadChatterbox()
    {
        if (await TtsTry("cb.state", null, _cErr) is { } s)
            RenderCb(s);
        if (await TtsTry("cb.voices", null, _cListErr) is { } l)
            RenderCbVoices(l, push: false);
    }

    // The install row: the status in place; the buttons rebuilt only when what they offer changes (a progress push keeps Cancel).
    private void RenderCb(JsonElement s)
    {
        _cState = s;
        bool F(string k) => s.GetProperty(k).GetBoolean();
        _cStatus.Text = S(s, "status");
        var ready = F("voicesReady");
        _cHint.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        _cSection.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        var (installing, installed, canRetry, removing) = (F("installing"), F("installed"), F("canRetry"), F("removing"));
        var key = $"{installing} {installed} {canRetry} {removing} {S(s, "removeText")}";
        if (key == _cKey)
            return;
        _cKey = key;
        _cActs.Children.Clear();
        void Act(string text, string automation, Func<Task> run)
        {
            var a = TtsChip(text);
            a.Margin = new Thickness(8, 0, 0, 0);
            a.IsEnabled = !removing;
            AutomationProperties.SetName(a, automation);
            a.Click += async (_, _) =>
            {
                if (_cBusy) // a second click while the last one is in flight
                    return;
                _cBusy = true;
                try { await run(); }
                finally { _cBusy = false; }
            };
            _cActs.Children.Add(a);
        }
        if (installing)
            Act("Cancel", "Cancel the Chatterbox install", () => CbRuntime("cb.cancel"));
        else
        {
            if (!installed || canRetry)
                Act(canRetry ? "Retry" : "Install", canRetry ? "Retry Chatterbox" : "Install Chatterbox", () => CbRuntime("cb.install"));
            if (installed)
                Act("Uninstall", "Uninstall Chatterbox", () =>
                    Choose("Remove Chatterbox", S(_cState, "removeText"), ("Remove", "remove")) is null ? Task.CompletedTask : CbRuntime("cb.uninstall", new { confirmed = true }));
        }
    }

    private async Task TtsRelistCb()
    {
        try { RenderCbVoices(await TtsCall("cb.voices"), push: true); }
        catch (TtsCommandException) { }
    }

    private async Task CbRuntime(string cmd, object? args = null)
    {
        if (await TtsTry(cmd, args, _cErr) is { } s)
            RenderCb(s);
    }

    // The voices: Default (built in) and the saved ones. A push skips a list in use; a row acts on the voice as it is now, or refuses.
    private void RenderCbVoices(JsonElement list, bool push)
    {
        _cVoices = list;
        if (push && TtsInUse(_cList))
            return;
        _cList.Children.Clear();
        TextBox? renameBox = null;
        foreach (var v in list.EnumerateArray())
        {
            var name = S(v, "name");
            var play = TtsChip("▶");
            AutomationProperties.SetName(play, "Play " + name);
            play.Click += async (_, _) => await TtsTry("cb.play", new { name }, _cListErr);
            var body = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            if (_cRenaming == name)
            {
                var box = renameBox = new TextBox { Text = name, MinHeight = 28, VerticalContentAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(box, "Rename " + name);
                var busy = false;
                async Task Commit()
                {
                    var to = box.Text.Trim();
                    if (_cRenaming != name || busy)
                        return; // already committed or cancelled
                    if (to == name)
                    {
                        _cRenaming = "";
                        var field = (FrameworkElement)box.Parent;
                        if (field.Parent is Panel host)
                            host.Children[host.Children.IndexOf(field)] = TtsSavedName(name);
                        return;
                    }
                    busy = true;
                    try
                    {
                        var r = await TtsCall("cb.rename", new { from = name, to });
                        if (_cRenaming == name)
                            _cRenaming = "";
                        RenderCbVoices(r, push: false);
                        _cListErr.Text = "";
                    }
                    catch (TtsCommandException e) { _cListErr.Text = e.Message; } // the box stays open
                    busy = false;
                }
                box.KeyDown += (_, e) =>
                {
                    if (e.Key == Key.Enter)
                        _ = Commit();
                    else if (e.Key == Key.Escape)
                    {
                        _cRenaming = "";
                        RenderCbVoices(_cVoices, push: false);
                        _cListErr.Text = "";
                    }
                };
                box.LostFocus += (_, _) => _ = Commit();
                body.Children.Add(TtsField(box, 220));
            }
            else
                body.Children.Add(TtsSavedName(name));
            body.Children.Add(TtsText(S(v, "detail"), 12, muted: true));
            var acts = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            void Act(string text, Action run)
            {
                var a = TtsChip(text);
                a.Margin = new Thickness(6, 0, 0, 0);
                AutomationProperties.SetName(a, $"{text} {name}");
                a.Click += (_, _) =>
                {
                    if (!_cVoices.EnumerateArray().Any(x => S(x, "name") == name)) // a stale row: the voice went elsewhere
                        _cListErr.Text = "No such Chatterbox voice: " + name;
                    else
                        run();
                };
                acts.Children.Add(a);
            }
            if (!v.GetProperty("builtIn").GetBoolean())
            {
                Act("Rename", () =>
                {
                    _cRenaming = name;
                    RenderCbVoices(_cVoices, push: false);
                });
                Act("Delete", () =>
                {
                    if (Choose("Delete Chatterbox voice", $"Delete \"{name}\" and its clip?", ("Delete", "delete")) is not null)
                        _ = CbVoicesCall("cb.delete", new { name, confirmed = true });
                });
            }
            DockPanel.SetDock(play, Dock.Left);
            DockPanel.SetDock(acts, Dock.Right);
            _cList.Children.Add(new DockPanel { Margin = new Thickness(0, 4, 0, 4), Tag = "TtsCbVoice:" + name, Children = { play, acts, body } });
        }
        if (renameBox is not null)
        {
            renameBox.Focus();
            renameBox.SelectAll();
        }
    }

    private async Task CbVoicesCall(string cmd, object args)
    {
        if (await TtsTry(cmd, args, _cListErr) is { } l)
            RenderCbVoices(l, push: false);
    }
}
