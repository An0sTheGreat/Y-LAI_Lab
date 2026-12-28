using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace AgentOrchestrator;

// --video-smoke's volume button (Markdown.VolumeButton): a chat video's player and the Video Generation tab's start at the saved level
// and mute; a click on one mutes both and saves VideoMuted at once; its slider at 40 unmutes both at 0.4 and saves the level after the
// debounce; a new player starts at the state of the moment; the glyph and automation name follow. The volume settings are put back after.
public partial class MainWindow
{
    private async Task<bool> VolumeSmoke()
    {
        bool Fail(string why) { Console.Error.WriteLine("video-smoke: volume: " + why); return false; }
        static Button Volume(DependencyObject d) => SmokeFind<Button>(d, b => b.Tag is Popup)!;
        static MediaElement Player(DependencyObject d) => SmokeFind<MediaElement>(d, _ => true)!;
        static Slider Level(Button b) => SmokeFind<Slider>(((Popup)b.Tag).Child, _ => true)!;
        var before = (_settings.VideoVolume, _settings.VideoMuted);
        var file = Path.Combine(AppSettings.DataRoot, "smoke-volume.mp4");
        File.WriteAllBytes(file, new byte[16]);
        OpenVideos();
        var tab = SmokeFind<Button>(VideosView, b => b.Tag is Popup);
        var chat = Markdown.VideoElement(file);
        _vidGallery.Children.Add(chat); // shown, so its button is live beside the tab's
        try
        {
            await Task.Delay(300);
            if (tab is null || Volume(chat) is not { } chatButton)
                return Fail($"no volume button: tab {tab is not null}, chat {Volume(chat) is not null}");
            var saved = before.VideoMuted ? 0 : before.VideoVolume;
            if (_vidPlayer.Volume != saved || Player(chat).Volume != saved || _vidPlayer.IsMuted != before.VideoMuted || Player(chat).IsMuted != before.VideoMuted)
                return Fail($"the players don't start at the saved {saved}: tab {_vidPlayer.Volume}, chat {Player(chat).Volume}");
            if (before.VideoMuted)
                SmokeClick(tab); // the checks below start unmuted

            SmokeClick(chatButton);
            if (_vidPlayer.Volume != 0 || Player(chat).Volume != 0 || !_vidPlayer.IsMuted || !AppSettings.Load().VideoMuted)
                return Fail($"a click didn't mute both and save it: tab {_vidPlayer.Volume}, chat {Player(chat).Volume}, saved muted {AppSettings.Load().VideoMuted}");
            if ((string)tab.Content != "\uE74F" || AutomationProperties.GetName(tab) != "Unmute video" || (string)tab.ToolTip != "Muted")
                return Fail($"a muted button shows {(int)((string)tab.Content)[0]:X}, \"{AutomationProperties.GetName(tab)}\"");
            if (Player(Markdown.VideoElement(file)).Volume != 0)
                return Fail("a new player doesn't start muted");

            Level(tab).Value = 40;
            if (_vidPlayer.Volume != 0.4 || Player(chat).Volume != 0.4 || Player(chat).IsMuted || Level(chatButton).Value != 40)
                return Fail($"the slider at 40: tab {_vidPlayer.Volume}, chat {Player(chat).Volume} (slider {Level(chatButton).Value})");
            if ((string)chatButton.Content != "\uE994" || AutomationProperties.GetName(chatButton) != "Mute video" || (string)chatButton.ToolTip != "Volume 40%")
                return Fail($"a button at 40 shows {(int)((string)chatButton.Content)[0]:X}, \"{AutomationProperties.GetName(chatButton)}\", \"{chatButton.ToolTip}\"");
            await Task.Delay(600); // the slider's save waits 300 ms
            if (AppSettings.Load() is not { VideoVolume: 0.4, VideoMuted: false })
                return Fail($"the slider's level wasn't saved: {AppSettings.Load().VideoVolume}, muted {AppSettings.Load().VideoMuted}");
            if (Player(Markdown.VideoElement(file)).Volume != 0.4)
                return Fail("a new player doesn't start at 0.4");

            SmokeClick(tab);
            SmokeClick(tab);
            if (_vidPlayer.Volume != 0.4 || Player(chat).Volume != 0.4)
                return Fail($"an unmute didn't restore 0.4: tab {_vidPlayer.Volume}, chat {Player(chat).Volume}");
            return true;
        }
        finally
        {
            _vidGallery.Children.Remove(chat);
            (Markdown.VideoVolume, Markdown.VideoMuted) = (_settings.VideoVolume, _settings.VideoMuted) = before;
            _settings.Save();
            try { File.Delete(file); } catch (IOException) { }
        }
    }
}
