using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Mimi.Core.ViewModels;
using Mimi.Core;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;

namespace Mimi.App.Controls;

/// <summary>
/// A file in the chat (media.md 2.2): a picture shows inline (loaded with the token, click = full size in the
/// app), sound and video play where they are, anything else is a button: a type that is read is downloaded to the
/// cache and opened with its app, any other is only saved (Desktop/DownloadedFiles.cs). A file removed after the
/// retention period shows its name and caption only.
/// </summary>
public sealed class AttachmentView : ContentControl
{
    public static readonly DependencyProperty FileProperty =
        DependencyProperty.Register(nameof(File), typeof(FileItem), typeof(AttachmentView), new PropertyMetadata(null, (d, _) => ((AttachmentView)d).Build()));

    public FileItem? File
    {
        get => (FileItem?)GetValue(FileProperty);
        set => SetValue(FileProperty, value);
    }

    private static Brush Brush(string key) => (Brush)Application.Current.Resources[key];

    private MediaPlayer? player;
    private InMemoryRandomAccessStream? sound;

    public AttachmentView()
    {
        // A row scrolled away or a chat left behind stops playing (a re-parented row is still loaded).
        Unloaded += (_, _) =>
        {
            if (!IsLoaded && player is not null) Build();
        };
    }

    private void StopPlaying()
    {
        if (player is null) return;
        player.Pause();
        player.Source = null;
        player.Dispose();
        player = null;
        sound?.Dispose();
        sound = null;
    }

    private async void Build()
    {
        StopPlaying();
        var file = File;
        if (file is null)
        {
            Content = null;
            return;
        }
        if (file.Gone)
        {
            Content = new TextBlock { Text = Loc.T("chat.deleted_after_the_retention_period", ("name", file.Name), ("caption", file.Caption)), Foreground = Brush("MimiMutedBrush"), FontSize = 12, TextWrapping = TextWrapping.Wrap };
            return;
        }
        var open = new Button { Padding = new Thickness(8, 4, 8, 4), HorizontalAlignment = HorizontalAlignment.Left };
        // What one click does: open it, or only save it (a type that could run something).
        ToolTipService.SetToolTip(open, Mimi.Core.Desktop.DownloadedFiles.CanOpen(Mimi.Core.Desktop.DownloadedFiles.SafeName(file.Name)) ? Loc.T("chat.open_file") : Loc.T("chat.save_as"));
        var isImage = file.Kind == "image" && file.Mime is "image/png" or "image/jpeg" or "image/webp" or "image/gif";
        var plays = file.Kind is "audio" or "video" && Mimi.Core.Desktop.DownloadedFiles.CanOpen(Mimi.Core.Desktop.DownloadedFiles.SafeName(file.Name));
        if (plays) ToolTipService.SetToolTip(open, Loc.T("chat.play"));
        // Dragged out to Explorer or another program, it goes as the file itself (fetched only if really dragged).
        open.CanDrag = true;
        open.DragStarting += async (_, args) =>
        {
            if (App.Instance is not { } app) return;
            var deferral = args.GetDeferral();
            try
            {
                args.Data.RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
                args.Data.SetStorageItems([await app.FileToDrag(file)]);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException)
            {
                args.Cancel = true;
            }
            finally
            {
                deferral.Complete();
            }
        };
        BitmapImage? shown = null;
        open.Click += async (_, _) =>
        {
            // WP1f: the row holds the picture at its shown width; a bigger size is fetched only when
            // opened — at the dialog's size bucket, not the file's (WP4 S1: a 6000 px phone photo
            // decoded whole just to fill a window is ~100 MB of RAM for nothing).
            if (shown is not null) await ShowPicture(file, await (App.Instance?.Images.Get(file.Path, 2048) ?? Task.FromResult<BitmapImage?>(null)) ?? shown);
            else if (plays) await Play(file, open);
            else await (App.Instance?.OpenFile(file) ?? Task.CompletedTask);
        };
        if (isImage && App.Instance?.Images is { } images)
        {
            const double ShownWidth = 360;
            var picture = new Image { MaxHeight = 260, MaxWidth = ShownWidth, Stretch = Stretch.Uniform };
            open.Padding = new Thickness(0);
            // WP1f: a grey box with the name holds the place until the picture arrives (slow link).
            open.Content = Placeholder(file);
            Content = open;
            AutomationProperties.SetName(open, file.Name);
            // WP1f: asked at the width it is shown (?w=, times the screen scale); WP4 may also touch this.
            var scale = XamlRoot?.RasterizationScale ?? 1.0;
            var bitmap = await images.Get(file.Path, (int)Math.Ceiling(ShownWidth * scale));
            if (File != file) return;
            if (bitmap is not null)
            {
                picture.Source = shown = bitmap;
                open.Content = picture;
            }
            else open.Content = new TextBlock { Text = $"🖼 {file.Name}" };
            return;
        }
        var icon = plays ? Ui.GlyphPlay : file.Kind switch { "audio" => Ui.GlyphAudio, "video" => Ui.GlyphVideo, "image" => Ui.GlyphPicture, _ => Ui.GlyphDocument };
        var label = new StackPanel { Spacing = 2 };
        label.Children.Add(Ui.Row(8, new FontIcon { Glyph = icon, FontSize = 14 }, new TextBlock { Text = file.Name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 290 }));
        if (file.Caption.Length > 0) label.Children.Add(new TextBlock { Text = file.Caption, FontSize = 11, Foreground = Brush("MimiMutedBrush"), TextWrapping = TextWrapping.Wrap, MaxLines = 3, MaxWidth = 320 });
        open.Content = label;
        Content = open;
    }

    /// <summary>The sound or video takes the button's place and starts. A format Windows cannot play gets the button back.</summary>
    private async Task Play(FileItem file, Button open)
    {
        if (App.Instance is not { } app) return;
        open.IsEnabled = false;
        try
        {
            var bytes = await app.Session.Api.Bytes(file.Path);
            if (File != file) return;
            StopPlaying();
            sound = new InMemoryRandomAccessStream();
            await sound.WriteAsync(bytes.AsBuffer());
            sound.Seek(0);
            var playing = player = new MediaPlayer { AutoPlay = true };
            playing.MediaFailed += (_, _) => DispatcherQueue.TryEnqueue(() =>
            {
                if (player != playing) return;
                StopPlaying();
                Content = Fallback(file);
            });
            playing.Source = MediaSource.CreateFromStream(sound, file.Mime);
            var element = new MediaPlayerElement { AreTransportControlsEnabled = true, Width = 360, HorizontalAlignment = HorizontalAlignment.Left };
            if (file.Kind == "video") element.MaxHeight = 260;
            else element.TransportControls.IsCompact = true;
            element.SetMediaPlayer(playing);
            var save = new HyperlinkButton { Content = Loc.T("chat.save_as"), FontSize = 11, Padding = new Thickness(0) };
            save.Click += async (_, _) => await app.SaveAs(file);
            var stack = new StackPanel { Spacing = 2 };
            stack.Children.Add(new TextBlock { Text = file.Name, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 360 });
            stack.Children.Add(element);
            stack.Children.Add(save);
            Content = stack;
        }
        catch (Exception error)
        {
            open.IsEnabled = true;
            app.ShowChatError(Loc.T("app.could_not_open", ("name", file.Name), ("message", error.Message)));
        }
    }

    /// <summary>WP1f: what shows while a picture is still coming (its size is not known before it arrives).</summary>
    private static Border Placeholder(FileItem file) => new()
    {
        Width = 240,
        Height = 160,
        CornerRadius = new CornerRadius(6),
        Background = Brush("MimiRaisedBrush"),
        Child = new TextBlock
        {
            Text = $"🖼 {file.Name}",
            FontSize = 12,
            Foreground = Brush("MimiMutedBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8),
        },
    };

    private static Button Fallback(FileItem file)
    {
        var button = new Button { Content = $"{Loc.T("chat.open_file")} — {file.Name}" };
        button.Click += async (_, _) => await (App.Instance?.OpenFile(file) ?? Task.CompletedTask);
        return button;
    }

    /// <summary>The picture at its size (zoom with the wheel + Ctrl or by pinching), with save and open.</summary>
    private async Task ShowPicture(FileItem file, BitmapImage bitmap)
    {
        if (XamlRoot is not { } root) return;
        var dialog = new ContentDialog
        {
            FlowDirection = LayoutDirection.Flow,
            XamlRoot = root,
            Title = file.Name,
            Content = new ScrollViewer
            {
                ZoomMode = ZoomMode.Enabled,
                MinZoomFactor = 1,
                MaxZoomFactor = 6,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollMode = ScrollMode.Auto,
                Content = new Image { Source = bitmap, Stretch = Stretch.Uniform, MaxWidth = Math.Max(200, root.Size.Width - 120), MaxHeight = Math.Max(160, root.Size.Height - 260) },
            },
            PrimaryButtonText = Loc.T("chat.save_as"),
            SecondaryButtonText = Loc.T("chat.open_file"),
            CloseButtonText = Loc.T("common.close"),
            DefaultButton = ContentDialogButton.Close,
        };
        dialog.Resources["ContentDialogMaxWidth"] = root.Size.Width;
        dialog.Resources["ContentDialogMaxHeight"] = root.Size.Height;
        ContentDialogResult answer;
        try
        {
            answer = await dialog.ShowAsync();
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return; // another dialog is open
        }
        if (App.Instance is not { } app) return;
        if (answer == ContentDialogResult.Primary) await app.SaveAs(file);
        else if (answer == ContentDialogResult.Secondary) await app.OpenFile(file);
    }
}
