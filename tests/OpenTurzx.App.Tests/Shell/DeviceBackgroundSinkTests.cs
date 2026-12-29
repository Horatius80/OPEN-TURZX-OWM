// SPDX-License-Identifier: GPL-3.0-or-later
// T795 slice 1 RED: picked background is held by the session sink and survives Stop/Start.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.ViewModels;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

public sealed class DeviceBackgroundSinkTests : IDisposable
{
    private const string ThemeId = "t795";
    private const string OtherThemeId = "t795b";
    private const string AssetKey = "assets/t795-background.png";
    private static readonly byte[] Png = { 1, 2, 3 };
    private static readonly byte[] PngB = { 9, 8, 7, 6 };
    private const string ThemeJson =
        "{\"schemaVersion\":\"1.0\",\"canvas\":{\"width\":64,\"height\":64},\"background\":\"#A0B0C0\",\"elements\":[]}";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "t795-sink-" + Guid.NewGuid().ToString("N"));
    private readonly string _settingsDir;
    private readonly string _libraryRoot;

    public DeviceBackgroundSinkTests()
    {
        _settingsDir = Directory.CreateDirectory(Path.Combine(_root, "settings")).FullName;
        _libraryRoot = Directory.CreateDirectory(Path.Combine(_root, "library")).FullName;
        WriteLibraryDir(_libraryRoot);
        WriteTheme(ThemeId, ThemeJson);
        WriteTheme(OtherThemeId, ThemeJson);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // ---- DONE_CRITERIA + primary path --------------------------------------------------------

    [Fact]
    public void ApplyBackground_while_stopped_returns_true_and_keeps_IsRunning_false()
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();
        rig.Sink.StopRun(id);

        bool ok = rig.Sink.ApplyBackground(id, ThemeId, Png);

        Assert.True(ok, "ApplyBackground on a stopped device must hold the override and return true.");
        Assert.False(rig.Sink.IsRunning(id));
    }

    [Fact]
    public void StartRun_after_stopped_apply_puts_the_override_into_the_session_theme()
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();
        rig.Sink.StopRun(id);
        Assert.True(rig.Sink.ApplyBackground(id, ThemeId, Png));

        Assert.True(rig.Sink.StartRun(id));

        OpenThemeDocument theme = ActiveTheme(rig.Sessions, id);
        OpenImageElement img = Assert.IsType<OpenImageElement>(theme.Elements[0]);
        Assert.Equal(AssetKey, img.Source);
        Assert.Equal(Png, theme.Assets[AssetKey]);
    }

    [Fact]
    public void Running_session_is_replaced_at_once_by_ApplyBackground()
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();

        Assert.True(rig.Sink.ApplyBackground(id, ThemeId, Png));

        OpenThemeDocument theme = ActiveTheme(rig.Sessions, id);
        Assert.IsType<OpenImageElement>(theme.Elements[0]);
        Assert.Equal(Png, theme.Assets[AssetKey]);
    }

    [Fact]
    public void BackgroundOf_returns_the_held_png_for_the_matching_theme_id_ignoring_case()
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();
        Assert.True(rig.Sink.ApplyBackground(id, ThemeId, Png));

        Assert.Equal(Png, rig.Sink.BackgroundOf(id, ThemeId.ToUpperInvariant()));
        Assert.Null(rig.Sink.BackgroundOf(id, OtherThemeId));
    }

    [Fact]
    public void Second_pick_replaces_the_first()
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();
        Assert.True(rig.Sink.ApplyBackground(id, ThemeId, Png));

        Assert.True(rig.Sink.ApplyBackground(id, ThemeId, PngB));

        Assert.Equal(PngB, rig.Sink.BackgroundOf(id, ThemeId));
        Assert.Equal(PngB, ActiveTheme(rig.Sessions, id).Assets[AssetKey]);
    }

    [Fact]
    public void Device_B_is_unaffected_by_the_override_on_device_A()
    {
        using var rig = new Rig(_settingsDir);
        string idA = rig.StartDiscoveredDevice();
        string idB = "other-device-b";
        Assert.True(rig.Sink.ApplyBackground(idA, ThemeId, Png));

        Assert.Null(rig.Sink.BackgroundOf(idB, ThemeId));
        Assert.Equal(Png, rig.Sink.BackgroundOf(idA, ThemeId));
    }

    [Fact]
    public void StopRun_then_StartRun_keeps_the_override_and_library_is_untouched()
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();
        Assert.True(rig.Sink.ApplyBackground(id, ThemeId, Png));
        string[] filesBefore = SnapshotLibrary();
        byte[] jsonBefore = File.ReadAllBytes(Path.Combine(_libraryRoot, ThemeId, "theme.json"));

        rig.Sink.StopRun(id);
        Assert.True(rig.Sink.StartRun(id));

        Assert.Equal(Png, ActiveTheme(rig.Sessions, id).Assets[AssetKey]);
        Assert.Equal(filesBefore, SnapshotLibrary());
        Assert.Equal(jsonBefore, File.ReadAllBytes(Path.Combine(_libraryRoot, ThemeId, "theme.json")));
    }

    [Fact]
    public void ApplyTheme_with_other_id_clears_the_override()
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();
        Assert.True(rig.Sink.ApplyBackground(id, ThemeId, Png));

        rig.Sink.ApplyTheme(id, OtherThemeId);

        Assert.Null(rig.Sink.BackgroundOf(id, ThemeId));
    }

    [Fact]
    public void ApplyTheme_with_same_id_clears_the_override()
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();
        Assert.True(rig.Sink.ApplyBackground(id, ThemeId, Png));

        rig.Sink.ApplyTheme(id, ThemeId);

        Assert.Null(rig.Sink.BackgroundOf(id, ThemeId));
    }

    [Fact]
    public void ApplyTheme_with_null_or_empty_id_does_not_clear_the_override()
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();
        Assert.True(rig.Sink.ApplyBackground(id, ThemeId, Png));

        rig.Sink.ApplyTheme(id, null);
        rig.Sink.ApplyTheme(id, "");

        Assert.Equal(Png, rig.Sink.BackgroundOf(id, ThemeId));
    }

    // ---- EDGE_CASES: rejected input keeps state, never throws -------------------------------

    [Fact]
    public void Missing_theme_folder_returns_false_and_keeps_previous_override()
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();
        Assert.True(rig.Sink.ApplyBackground(id, ThemeId, Png));

        bool ok = rig.Sink.ApplyBackground(id, "no-such-theme", PngB);

        Assert.False(ok);
        Assert.Equal(Png, rig.Sink.BackgroundOf(id, ThemeId));
        Assert.Null(rig.Sink.BackgroundOf(id, "no-such-theme"));
    }

    [Fact]
    public void Corrupt_theme_json_returns_false_and_stores_nothing()
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();
        WriteTheme(OtherThemeId, "{ this is not json");

        bool ok = rig.Sink.ApplyBackground(id, OtherThemeId, Png);

        Assert.False(ok);
        Assert.Null(rig.Sink.BackgroundOf(id, OtherThemeId));
    }

    [Fact]
    public void Null_or_empty_theme_id_returns_false()
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();

        Assert.False(rig.Sink.ApplyBackground(id, null!, Png));
        Assert.False(rig.Sink.ApplyBackground(id, "", Png));
    }

    [Fact]
    public void Null_or_empty_png_returns_false_and_keeps_previous_override()
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();
        Assert.True(rig.Sink.ApplyBackground(id, ThemeId, Png));

        Assert.False(rig.Sink.ApplyBackground(id, ThemeId, null!));
        Assert.False(rig.Sink.ApplyBackground(id, ThemeId, Array.Empty<byte>()));
        Assert.Equal(Png, rig.Sink.BackgroundOf(id, ThemeId));
    }

    [Fact]
    public void Sink_without_a_session_for_the_id_still_holds_the_override_and_returns_true()
    {
        using var rig = new Rig(_settingsDir);

        Assert.True(rig.Sink.ApplyBackground("never-connected", ThemeId, Png));
        Assert.Equal(Png, rig.Sink.BackgroundOf("never-connected", ThemeId));
    }

    // ---- EDGE_CASES: WithBackground document rules ------------------------------------------

    [Fact]
    public void WithBackground_replaces_a_video_layer_at_zero()
    {
        OpenElement video = Assert.IsType<OpenVideoElement>(OpenThemeLoader.CreateDefault("video", "v1"));
        OpenThemeDocument src = DocWith(video);

        OpenThemeDocument doc = SessionLiveDeviceSink.WithBackground(src, Png);

        Assert.IsType<OpenImageElement>(doc.Elements[0]);
        Assert.DoesNotContain(doc.Elements, e => e is OpenVideoElement);
    }

    [Fact]
    public void WithVideoBackground_removes_other_videos_and_leaves_exactly_one_video()
    {
        OpenElement text = Assert.IsType<OpenLabelElement>(OpenThemeLoader.CreateDefault("label", "t1"));
        OpenElement video = Assert.IsType<OpenVideoElement>(OpenThemeLoader.CreateDefault("video", "v1"));
        OpenThemeDocument src = DocWith(text, video);
        byte[] newVideo = { 4, 5, 6 };
        byte[] newStill = { 7, 8 };

        OpenThemeDocument doc = SessionLiveDeviceSink.WithVideoBackground(src, "t796-new.mp4", newVideo, newStill);

        Assert.Equal(1, doc.Elements.Count(e => e is OpenVideoElement));
        OpenVideoElement layer = Assert.IsType<OpenVideoElement>(doc.Elements[0]);
        Assert.Equal("assets/t796-new.mp4", layer.Source);
        Assert.Equal(newVideo, doc.Assets["assets/t796-new.mp4"]);
        Assert.Same(text, doc.Elements[1]);
    }

    [Fact]
    public void WithBackground_keeps_a_non_media_element_at_zero_below_the_image()
    {
        OpenElement text = Assert.IsType<OpenLabelElement>(OpenThemeLoader.CreateDefault("label", "t1"));
        OpenThemeDocument src = DocWith(text);

        OpenThemeDocument doc = SessionLiveDeviceSink.WithBackground(src, Png);

        Assert.IsType<OpenImageElement>(doc.Elements[0]);
        Assert.Same(text, doc.Elements[1]);
    }

    [Fact]
    public void WithBackground_works_on_an_empty_element_list()
    {
        OpenThemeDocument src = DocWith();

        OpenThemeDocument doc = SessionLiveDeviceSink.WithBackground(src, Png);

        Assert.Single(doc.Elements);
        Assert.IsType<OpenImageElement>(doc.Elements[0]);
        Assert.Equal(Png, doc.Assets[AssetKey]);
    }

    [Fact]
    public void WithBackground_does_not_mutate_the_source_document()
    {
        OpenElement video = Assert.IsType<OpenVideoElement>(OpenThemeLoader.CreateDefault("video", "v2"));
        OpenThemeDocument src = DocWith(video);
        int elementsBefore = src.Elements.Count;
        int assetsBefore = src.Assets.Count;

        _ = SessionLiveDeviceSink.WithBackground(src, Png);

        Assert.Equal(elementsBefore, src.Elements.Count);
        Assert.Same(video, src.Elements[0]);
        Assert.Equal(assetsBefore, src.Assets.Count);
        Assert.False(src.Assets.ContainsKey(AssetKey));
    }

    // ---- EDGE_CASES: ViewModel guards -------------------------------------------------------

    [Fact]
    public void VM_ApplyBackground_forwards_the_fresh_stored_theme_id_to_the_sink()
    {
        var info = new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0);
        var store = new FakeDeviceSettingsStore();
        store.Seed("dev-1", Settings(ThemeId));
        var sink = new RecordingSink();
        var vm = new DeviceDetailViewModel(info, new FakeDialogService(), store, sink, new FakeDebounceClock(), new FakeDeviceSource(info));

        bool ok = vm.ApplyBackground(Png);

        Assert.True(ok);
        Assert.Equal(("dev-1", ThemeId, Png), Assert.Single(sink.Applied));
        Assert.Equal(Png, vm.CurrentBackground());
    }

    [Fact]
    public void VM_ApplyBackground_while_running_forwards_to_the_sink()
    {
        var info = new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0);
        var store = new FakeDeviceSettingsStore();
        store.Seed("dev-1", Settings(ThemeId));
        var sink = new RecordingSink();
        var vm = new DeviceDetailViewModel(info, new FakeDialogService(), store, sink, new FakeDebounceClock(), new FakeDeviceSource(info));
        vm.ToggleRunCommand.Execute(null);
        Assert.True(vm.ThemeRunning, "precondition: VM must be running");

        bool ok = vm.ApplyBackground(Png);

        Assert.True(ok);
        Assert.Equal(("dev-1", ThemeId, Png), Assert.Single(sink.Applied));
    }

    [Fact]
    public void VM_ApplyBackground_without_sink_or_store_returns_false_and_does_not_throw()
    {
        var info = new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0);
        var vm = new DeviceDetailViewModel(info, new FakeDialogService(), null!, null!, null!, null!);

        bool ok = vm.ApplyBackground(Png);

        Assert.False(ok);
        Assert.Null(vm.CurrentBackground());
    }

    [Fact]
    public void VM_ApplyBackground_with_empty_png_or_no_theme_id_returns_false()
    {
        var info = new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0);
        var store = new FakeDeviceSettingsStore();
        store.Seed("dev-1", Settings(null));
        var sink = new RecordingSink();
        var vm = new DeviceDetailViewModel(info, new FakeDialogService(), store, sink, new FakeDebounceClock(), new FakeDeviceSource(info));

        Assert.False(vm.ApplyBackground(Png));
        Assert.False(vm.ApplyBackground(Array.Empty<byte>()));
        Assert.Empty(sink.Applied);
    }

    [Fact]
    public void VM_ApplyBackgroundVideo_forwards_the_stored_theme_id_also_while_running()
    {
        var info = new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0);
        var store = new FakeDeviceSettingsStore();
        store.Seed("dev-1", Settings(ThemeId));
        var sink = new RecordingSink();
        var vm = new DeviceDetailViewModel(info, new FakeDialogService(), store, sink, new FakeDebounceClock(), new FakeDeviceSource(info));

        Assert.True(vm.ApplyBackgroundVideo(VideoName, Video, Still));
        Assert.Equal(("dev-1", ThemeId, VideoName), Assert.Single(sink.AppliedVideos));

        vm.ToggleRunCommand.Execute(null);
        Assert.True(vm.ThemeRunning, "precondition: VM must be running");
        Assert.True(vm.ApplyBackgroundVideo(VideoName, Video, Still));
        Assert.Equal(2, sink.AppliedVideos.Count);
    }

    [Fact]
    public void VM_ApplyBackgroundVideo_without_sink_or_store_returns_false_and_does_not_throw()
    {
        var info = new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0);
        var vm = new DeviceDetailViewModel(info, new FakeDialogService(), null!, null!, null!, null!);

        Assert.False(vm.ApplyBackgroundVideo(VideoName, Video, Still));
    }

    // ---- T796a RED: video background layer ---------------------------------------------------

    private const string VideoName = "clip.mp4";
    private const string VideoAssetKey = "assets/clip.mp4";
    private const string StillAssetKey = "assets/t796-still.png";
    private static readonly byte[] Video = { 5, 5, 5, 5 };
    private static readonly byte[] Still = { 7, 7, 7 };

    [Fact]
    public void ApplyBackgroundVideo_while_stopped_returns_true_and_keeps_IsRunning_false()
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();
        rig.Sink.StopRun(id);

        bool ok = rig.Sink.ApplyBackgroundVideo(id, ThemeId, VideoName, Video, Still);

        Assert.True(ok, "ApplyBackgroundVideo on a stopped device must hold the video layer and return true.");
        Assert.False(rig.Sink.IsRunning(id));
    }

    [Fact]
    public void ApplyBackgroundVideo_makes_the_video_the_only_layer_with_still_as_preview()
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();
        rig.Sink.StopRun(id);
        Assert.True(rig.Sink.ApplyBackgroundVideo(id, ThemeId, VideoName, Video, Still));

        Assert.Equal(Still, rig.Sink.BackgroundOf(id, ThemeId));
        Assert.True(rig.Sink.StartRun(id));
        OpenThemeDocument theme = ActiveTheme(rig.Sessions, id);
        OpenVideoElement video = Assert.Single(theme.Elements.OfType<OpenVideoElement>());
        Assert.Equal(VideoAssetKey, video.Source);
        Assert.Equal(StillAssetKey, video.Still);
        Assert.Equal(Video, theme.Assets[VideoAssetKey]);
        Assert.Equal(Still, theme.Assets[StillAssetKey]);
        Assert.Empty(theme.Elements.OfType<OpenImageElement>());
    }

    [Fact]
    public void Running_session_is_replaced_at_once_by_ApplyBackgroundVideo()
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();

        Assert.True(rig.Sink.ApplyBackgroundVideo(id, ThemeId, VideoName, Video, Still));

        OpenVideoElement video = Assert.Single(ActiveTheme(rig.Sessions, id).Elements.OfType<OpenVideoElement>());
        Assert.Equal(VideoAssetKey, video.Source);
    }

    [Fact]
    public void Video_replaces_a_held_picture_layer()
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();
        Assert.True(rig.Sink.ApplyBackground(id, ThemeId, Png));

        Assert.True(rig.Sink.ApplyBackgroundVideo(id, ThemeId, VideoName, Video, Still));

        OpenThemeDocument theme = ActiveTheme(rig.Sessions, id);
        Assert.Empty(theme.Elements.OfType<OpenImageElement>());
        Assert.Single(theme.Elements.OfType<OpenVideoElement>());
        Assert.Equal(Still, rig.Sink.BackgroundOf(id, ThemeId));
    }

    [Fact]
    public void Picture_after_video_replaces_the_held_video_entry()
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();
        Assert.True(rig.Sink.ApplyBackgroundVideo(id, ThemeId, VideoName, Video, Still));

        Assert.True(rig.Sink.ApplyBackground(id, ThemeId, PngB));

        Assert.Equal(PngB, rig.Sink.BackgroundOf(id, ThemeId));
        Assert.Empty(ActiveTheme(rig.Sessions, id).Elements.OfType<OpenVideoElement>());
    }

    [Fact]
    public void Second_video_replaces_the_first_and_leaves_exactly_one_video()
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();
        Assert.True(rig.Sink.ApplyBackgroundVideo(id, ThemeId, VideoName, Video, Still));

        Assert.True(rig.Sink.ApplyBackgroundVideo(id, ThemeId, "second.mp4", PngB, Png));

        OpenVideoElement video = Assert.Single(ActiveTheme(rig.Sessions, id).Elements.OfType<OpenVideoElement>());
        Assert.Equal("assets/second.mp4", video.Source);
        Assert.Equal(Png, rig.Sink.BackgroundOf(id, ThemeId));
    }

    [Fact]
    public void ApplyBackgroundVideo_null_or_empty_inputs_return_false_and_hold_nothing()
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();
        rig.Sink.StopRun(id);

        Assert.False(rig.Sink.ApplyBackgroundVideo(id, "", VideoName, Video, Still));
        Assert.False(rig.Sink.ApplyBackgroundVideo(id, null!, VideoName, Video, Still));
        Assert.False(rig.Sink.ApplyBackgroundVideo(id, ThemeId, "", Video, Still));
        Assert.False(rig.Sink.ApplyBackgroundVideo(id, ThemeId, null!, Video, Still));
        Assert.False(rig.Sink.ApplyBackgroundVideo(id, ThemeId, VideoName, Array.Empty<byte>(), Still));
        Assert.False(rig.Sink.ApplyBackgroundVideo(id, ThemeId, VideoName, null!, Still));
        Assert.False(rig.Sink.ApplyBackgroundVideo(id, ThemeId, VideoName, Video, Array.Empty<byte>()));
        Assert.False(rig.Sink.ApplyBackgroundVideo(id, ThemeId, VideoName, Video, null!));
        Assert.Null(rig.Sink.BackgroundOf(id, ThemeId));
    }

    [Fact]
    public void ApplyBackgroundVideo_rejects_file_names_with_path_separators()
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();
        rig.Sink.StopRun(id);

        Assert.False(rig.Sink.ApplyBackgroundVideo(id, ThemeId, "dir/clip.mp4", Video, Still));
        Assert.False(rig.Sink.ApplyBackgroundVideo(id, ThemeId, "dir\\clip.mp4", Video, Still));
        Assert.Null(rig.Sink.BackgroundOf(id, ThemeId));
    }

    [Fact]
    public void ApplyBackgroundVideo_missing_theme_folder_returns_false_and_holds_nothing()
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();
        rig.Sink.StopRun(id);

        Assert.False(rig.Sink.ApplyBackgroundVideo(id, "no-such-theme", VideoName, Video, Still));
        Assert.Null(rig.Sink.BackgroundOf(id, "no-such-theme"));
    }

    [Fact]
    public void ApplyBackgroundVideo_leaves_library_files_untouched()
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();
        string[] filesBefore = SnapshotLibrary();
        byte[] jsonBefore = File.ReadAllBytes(Path.Combine(_libraryRoot, ThemeId, "theme.json"));

        Assert.True(rig.Sink.ApplyBackgroundVideo(id, ThemeId, VideoName, Video, Still));

        Assert.Equal(filesBefore, SnapshotLibrary());
        Assert.Equal(jsonBefore, File.ReadAllBytes(Path.Combine(_libraryRoot, ThemeId, "theme.json")));
    }

    [Fact]
    public void ApplyBackgroundVideo_survives_StopRun_then_StartRun()
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();
        Assert.True(rig.Sink.ApplyBackgroundVideo(id, ThemeId, VideoName, Video, Still));

        rig.Sink.StopRun(id);
        Assert.True(rig.Sink.StartRun(id));

        OpenVideoElement video = Assert.Single(ActiveTheme(rig.Sessions, id).Elements.OfType<OpenVideoElement>());
        Assert.Equal(VideoAssetKey, video.Source);
    }

    [Fact]
    public void ApplyBackgroundVideo_is_cleared_by_ApplyTheme_with_other_id()
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();
        Assert.True(rig.Sink.ApplyBackgroundVideo(id, ThemeId, VideoName, Video, Still));

        rig.Sink.ApplyTheme(id, OtherThemeId);

        Assert.Null(rig.Sink.BackgroundOf(id, ThemeId));
    }

    [Fact]
    public void ApplyBackgroundVideo_is_scoped_to_device_A_and_theme_id_ignores_case()
    {
        using var rig = new Rig(_settingsDir);
        string idA = rig.StartDiscoveredDevice();
        Assert.True(rig.Sink.ApplyBackgroundVideo(idA, ThemeId, VideoName, Video, Still));

        Assert.Null(rig.Sink.BackgroundOf("other-device-b", ThemeId));
        Assert.Equal(Still, rig.Sink.BackgroundOf(idA, ThemeId.ToUpperInvariant()));
    }

    // ---- helpers ----------------------------------------------------------------------------

    // ---- T809: a reconnect rebuilds the session; the held override must survive ---------------

    [Fact]
    public void Reconnect_of_a_running_device_keeps_the_image_background()
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();
        Assert.True(rig.Sink.ApplyBackground(id, ThemeId, Png));

        rig.Unplug();
        rig.Replug();

        OpenThemeDocument theme = ActiveTheme(rig.Sessions, id);
        OpenImageElement img = Assert.IsType<OpenImageElement>(Assert.Single(theme.Elements));
        Assert.Equal(AssetKey, img.Source);
        Assert.Equal(Png, theme.Assets[AssetKey]);
    }

    [Fact]
    public void Reconnect_of_a_running_device_keeps_exactly_one_video_layer_at_the_bottom()
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();
        Assert.True(rig.Sink.ApplyBackgroundVideo(id, ThemeId, VideoName, Video, Still));

        rig.Unplug();
        rig.Replug();

        OpenThemeDocument theme = ActiveTheme(rig.Sessions, id);
        OpenVideoElement video = Assert.IsType<OpenVideoElement>(theme.Elements[0]);
        Assert.Single(theme.Elements.OfType<OpenVideoElement>());
        Assert.Equal(VideoAssetKey, video.Source);
        Assert.Equal(Video, theme.Assets[VideoAssetKey]);
    }

    [Fact]
    public void Reconnect_without_override_rebuilds_from_the_config_theme()
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();

        rig.Unplug();
        rig.Replug();

        OpenThemeDocument theme = ActiveTheme(rig.Sessions, id);
        Assert.Equal("Theme 68", theme.Name);
        Assert.Empty(theme.Elements);
    }

    [Theory]
    [InlineData(OtherThemeId, false)]
    [InlineData(null, true)]
    [InlineData("", true)]
    public void ApplyTheme_drops_the_override_only_for_a_real_theme_id(string? themeId, bool kept)
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();
        Assert.True(rig.Sink.ApplyBackground(id, ThemeId, Png));
        rig.Sink.ApplyTheme(id, themeId);

        rig.Unplug();
        rig.Replug();

        OpenThemeDocument theme = ActiveTheme(rig.Sessions, id);
        Assert.Equal(kept, theme.Assets.ContainsKey(AssetKey));
    }

    [Fact]
    public void Reconnect_after_the_held_theme_folder_is_deleted_starts_with_the_config_theme()
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();
        Assert.True(rig.Sink.ApplyBackground(id, ThemeId, Png));
        rig.Unplug();
        Directory.Delete(Path.Combine(_libraryRoot, ThemeId), recursive: true);

        rig.Replug();

        OpenThemeDocument theme = ActiveTheme(rig.Sessions, id);
        Assert.Equal("Theme 68", theme.Name);
        Assert.Empty(theme.Elements);
    }

    [Fact]
    public void Reconnect_of_a_stopped_device_stays_stopped_and_StartRun_has_the_override()
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();
        rig.Sink.StopRun(id);
        Assert.True(rig.Sink.ApplyBackground(id, ThemeId, Png));

        rig.Unplug();
        rig.Plug();

        Assert.False(rig.Sink.IsRunning(id));
        Assert.True(rig.Sink.StartRun(id));
        Assert.Equal(Png, ActiveTheme(rig.Sessions, id).Assets[AssetKey]);
    }

    [Fact]
    public void Two_reconnects_keep_a_single_background_layer()
    {
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();
        Assert.True(rig.Sink.ApplyBackground(id, ThemeId, Png));

        rig.Unplug();
        rig.Replug();
        rig.Unplug();
        rig.Replug();

        Assert.IsType<OpenImageElement>(Assert.Single(ActiveTheme(rig.Sessions, id).Elements));
    }

    private static DeviceSettingsDto Settings(string? activeThemeId) =>
        new("Panel A", 10, false, 0, 0, 0, 0, 0, activeThemeId, Array.Empty<ScheduleRowDto>());

    private static OpenThemeDocument DocWith(params OpenElement[] elements) => new()
    {
        Canvas = new OpenCanvas { Width = 64, Height = 64 },
        Elements = elements,
        Assets = new Dictionary<string, byte[]>(StringComparer.Ordinal),
    };

    // ---- T872: themes that live only in a <W>x<H> folder --------------------------------------

    private const string SizedThemeId = "t872";

    private void WriteSizedTheme()
    {
        string folder = Directory.CreateDirectory(Path.Combine(_libraryRoot, "64x64", SizedThemeId)).FullName;
        File.WriteAllText(Path.Combine(folder, "theme.json"), ThemeJson.Replace("#A0B0C0", "#112233"));
    }

    [Fact]
    public void ApplyTheme_loads_a_theme_from_a_resolution_folder()
    {
        WriteSizedTheme();
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();

        rig.Sink.ApplyTheme(id, SizedThemeId);

        Assert.Equal("#112233", ActiveTheme(rig.Sessions, id).Background);
    }

    [Fact]
    public void ApplyBackground_applies_to_a_theme_in_a_resolution_folder()
    {
        WriteSizedTheme();
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();

        Assert.True(rig.Sink.ApplyBackground(id, SizedThemeId, Png));

        Assert.Equal(AssetKey, Assert.IsType<OpenImageElement>(ActiveTheme(rig.Sessions, id).Elements[0]).Source);
    }

    [Fact]
    public void Rebuilt_session_override_loads_a_theme_from_a_resolution_folder()
    {
        WriteSizedTheme();
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();
        Assert.True(rig.Sink.ApplyBackground(id, SizedThemeId, Png));

        rig.Unplug();
        rig.Replug();

        OpenThemeDocument theme = ActiveTheme(rig.Sessions, id);
        Assert.Equal("#112233", theme.Background);
        Assert.Equal(AssetKey, Assert.IsType<OpenImageElement>(theme.Elements[0]).Source);
    }

    [Fact]
    public void Failed_theme_load_writes_one_warn_line_and_does_not_throw()
    {
        string logDir = Path.Combine(_root, "log");
        var log = new OpenTurzx.Core.Logging.RollingLog(new OpenTurzx.Core.Logging.RollingLogOptions { Directory = logDir });
        using var rig = new Rig(_settingsDir, log);
        string id = rig.StartDiscoveredDevice();

        rig.Sink.ApplyTheme(id, "no-such-theme");
        log.Dispose();

        string line = Assert.Single(Directory.GetFiles(logDir).SelectMany(File.ReadAllLines), l => l.Contains("WARN"));
        Assert.Contains("device", line);
        Assert.Contains("ApplyTheme", line);
        Assert.Contains("Exception", line);
    }

    [Fact]
    public void Failed_theme_load_through_the_composed_DetailSink_writes_one_warn_line()
    {
        string logDir = Path.Combine(_root, "composed-log");
        var log = new OpenTurzx.Core.Logging.RollingLog(new OpenTurzx.Core.Logging.RollingLogOptions { Directory = logDir });
        using var rig = new Rig(_settingsDir);
        string id = rig.StartDiscoveredDevice();
        using var devices = new ComposedDevices(rig.Runtime, rig.Sessions) { Log = log };
        MainWindowHost host = MainWindowHost.Compose(_settingsDir, "en", noActivate: true, autostart: null, devices, useRealLibrary: false);

        host.DetailSink!.ApplyTheme(id, "no-such-theme");
        log.Dispose();

        string[] lines = Directory.Exists(logDir) ? Directory.GetFiles(logDir).SelectMany(File.ReadAllLines).ToArray() : Array.Empty<string>();
        string line = Assert.Single(lines, l => l.Contains("WARN"));
        Assert.Contains("device", line);
        Assert.Contains("ApplyTheme", line);
    }

    private void WriteLibraryDir(string dir)
        => File.WriteAllText(Path.Combine(_settingsDir, "settings.json"),
            "{\"schemaVersion\":1,\"themes\":{\"libraryDir\":" + System.Text.Json.JsonSerializer.Serialize(dir) + "}}");

    private void WriteTheme(string id, string json)
    {
        string folder = Directory.CreateDirectory(Path.Combine(_libraryRoot, id)).FullName;
        File.WriteAllText(Path.Combine(folder, "theme.json"), json);
    }

    private string[] SnapshotLibrary()
        => Directory.GetFiles(_libraryRoot, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(_libraryRoot, f)).OrderBy(f => f, StringComparer.Ordinal).ToArray();

    private static OpenThemeDocument ActiveTheme(DeviceSessionManager sessions, string id)
    {
        const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        var map = (System.Collections.IDictionary)typeof(DeviceSessionManager).GetField("_sessions", Any)!.GetValue(sessions)!;
        object session = map[id]!;
        object? theme = session.GetType().GetProperty("Theme", Any)?.GetValue(session) ?? session.GetType().GetField("Theme", Any)?.GetValue(session);
        return Assert.IsType<OpenThemeDocument>(theme);
    }

    private sealed class RecordingSink : ILiveDeviceSink
    {
        public List<(string Id, string ThemeId, byte[] Png)> Applied { get; } = new();
        public List<(string Id, string ThemeId, string FileName)> AppliedVideos { get; } = new();

        public void ApplyBrightness(string id, int percent) { }
        public void ApplyDisplay(string id, int rotation, int flip) { }
        public void ApplyModes(string id, int startMode, int offlineMode) { }
        public void ApplyTheme(string id, string? themeId) { }
        public bool StartRun(string id) => true;
        public void StopRun(string id) { }
        public bool IsRunning(string id) => false;
        public bool ApplyBackground(string id, string themeId, byte[] png)
        {
            Applied.Add((id, themeId, png));
            return true;
        }
        public bool ApplyBackgroundVideo(string id, string themeId, string fileName, byte[] video, byte[] still)
        {
            AppliedVideos.Add((id, themeId, fileName));
            return true;
        }
        public byte[]? BackgroundOf(string id, string themeId)
        {
            for (var i = Applied.Count - 1; i >= 0; i--)
            {
                var entry = Applied[i];
                if (entry.Id == id && entry.ThemeId == themeId)
                {
                    return entry.Png;
                }
            }
            return null;
        }
    }

    // Real DeviceRuntime + DeviceSessionManager on a manual clock; only the USB link and frame source are fakes.
    private sealed class Rig : IDisposable
    {
        private readonly List<string> _seenIds = new();
        private readonly ManualScheduler _scheduler = new();
        private readonly RecordingLink _link = new();
        private readonly DeviceRuntime _runtime;
        private readonly List<DeviceCandidate> _found;

        public DeviceSessionManager Sessions { get; }
        public SessionLiveDeviceSink Sink { get; }
        public DeviceRuntime Runtime => _runtime;

        public Rig(string settingsDir, OpenTurzx.Core.Logging.RollingLog? log = null)
        {
            _found = new List<DeviceCandidate> { Candidate };
            _runtime = new DeviceRuntime(() => _found.ToList(), _ => _link, _scheduler);
            var theme = new OpenThemeDocument { Name = "Theme 68" };
            var initial = new FrameRenderOptions(HideData: false, Fahrenheit: false, OfflineClock: true, BurnPrevent: false);
            Sessions = new DeviceSessionManager(
                _runtime,
                id => { _seenIds.Add(id); return new DeviceSessionConfig(theme, 90, new FrameDeviceSettings(), Brightness: 40, RenderOptions: initial); },
                (_, _) => new BlankSource(),
                _scheduler,
                new SchedulerClock(_scheduler));
            Sink = new SessionLiveDeviceSink(_runtime, Sessions, settingsDir, log);
        }

        public string StartDiscoveredDevice()
        {
            _runtime.StartDiscovery();
            _scheduler.Advance(TimeSpan.FromSeconds(5));
            return Assert.Single(_seenIds.Distinct());
        }

        private static DeviceCandidate Candidate => new(TransportChoice.Wch, 0x1234, 0x5678, "T795-SER", "");

        public void Unplug()
        {
            string id = Assert.Single(_seenIds.Distinct());
            _found.Clear();
            _scheduler.Advance(TimeSpan.FromSeconds(5));
            Assert.False(Sink.IsRunning(id));
        }

        public void Plug()
        {
            _found.Add(Candidate);
            _scheduler.Advance(TimeSpan.FromSeconds(5));
        }

        public void Replug()
        {
            Plug();
            Assert.True(Sink.IsRunning(Assert.Single(_seenIds.Distinct())));
        }

        public void Dispose() { }
    }

    private sealed class ManualScheduler : IDeviceScheduler
    {
        private sealed class Job
        {
            public TimeSpan Period;
            public TimeSpan Due;
            public Action Tick = () => { };
            public bool Cancelled;
        }

        private readonly List<Job> _jobs = new();
        public TimeSpan Now { get; private set; } = TimeSpan.Zero;

        public IDisposable Every(TimeSpan period, Action tick)
        {
            var job = new Job { Period = period, Due = Now + period, Tick = tick };
            _jobs.Add(job);
            return new Handle(() => job.Cancelled = true);
        }

        public void Advance(TimeSpan by)
        {
            TimeSpan end = Now + by;
            while (true)
            {
                Job? next = _jobs.Where(j => !j.Cancelled && j.Due <= end).OrderBy(j => j.Due).FirstOrDefault();
                if (next is null) break;
                Now = next.Due;
                next.Due += next.Period;
                next.Tick();
            }
            Now = end;
        }

        private sealed class Handle : IDisposable
        {
            private readonly Action _cancel;
            public Handle(Action cancel) => _cancel = cancel;
            public void Dispose() => _cancel();
        }
    }

    private sealed class SchedulerClock : ITimeSource
    {
        private readonly ManualScheduler _s;
        public SchedulerClock(ManualScheduler s) => _s = s;
        public long MonotonicMs => (long)_s.Now.TotalMilliseconds;
    }

    private sealed class RecordingLink : IDeviceLink, IDeviceIdentity
    {
        public string? PanelName => "88inch";
        public string? RomVersion => null;
        public DeviceTransportKind Kind => DeviceTransportKind.Wch;
        public int MinPeriodMs => 0;
        public bool Open() => true;
        public void Close() { }
        public bool SetBrightness(int percent) => true;
        public bool SetRotation(int degrees) => true;
        public bool PowerOff() => true;
        public bool Wake() => true;
        public bool Send(FrameDecisionKind kind, byte[] payload) => true;
    }

    private sealed class BlankSource : IFrameSource
    {
        public Bgra32Image RenderNext() => new(64, 32, new uint[64 * 32]);
    }
}
