using SoundForge.App.ViewModels;
using SoundForge.Audio.Playback;
using SoundForge.Core.Interfaces;
using SoundForge.Core.Models;
using SoundForge.Infrastructure.FileStorage;
using Xunit;

namespace SoundForge.App.Tests;

public sealed class LibraryViewModelTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "SoundForge-AppTests", Guid.NewGuid().ToString("N"));
    private readonly AppPaths _paths;
    private readonly ManagedAudioStore _files;
    private readonly FakeLibrary _library = new();
    private readonly FakeOrganization _organization;
    private readonly FakeEngine _engine = new();

    public LibraryViewModelTests()
    {
        _paths = new AppPaths(_root);
        _files = new ManagedAudioStore(_paths);
        _organization = new FakeOrganization(_library);
    }

    [Fact]
    public async Task AudioLibraryCombinesSearchAndCategoryAndSoundSetFilters()
    {
        var category = _organization.AddCategory("Games");
        var set = _organization.AddSet("Favorites");
        var matching = AddSound("Laser Blast", "laser.wav", category.Id);
        var otherInCategory = AddSound("Bell", "bell.wav", category.Id);
        var otherCategory = AddSound("Laser Click", "click.wav", null);
        _organization.AssignSound(matching.Id, category.Id);
        _organization.AssignSet(matching.Id, set.Id);
        _organization.AssignSound(otherInCategory.Id, category.Id);
        _organization.AssignSound(otherCategory.Id, null);

        using var viewModel = CreateLibraryViewModel();
        await viewModel.InitializeAsync(TestContext.Current.CancellationToken);
        viewModel.SelectedCategoryFilter = viewModel.CategoryFilters.Single(x => x.Id == category.Id);
        await viewModel.RefreshAsync(TestContext.Current.CancellationToken);
        viewModel.SelectedSoundSetFilter = viewModel.SoundSetFilters.Single(x => x.Id == set.Id);
        viewModel.SearchText = "LASER";
        await viewModel.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Equal([matching.Id], viewModel.Sounds.Select(x => x.Id));
    }

    [Fact]
    public async Task AudioLibraryShowsUncategorizedAndSearchesOriginalFilename()
    {
        var category = _organization.AddCategory("Assigned");
        AddSound("Short Name", "rare-original-track.wav", category.Id);
        var uncategorized = AddSound("Second", "second.wav", null);

        using var viewModel = CreateLibraryViewModel();
        await viewModel.InitializeAsync(TestContext.Current.CancellationToken);
        viewModel.SelectedCategoryFilter = viewModel.CategoryFilters.Single(x => x.IsUncategorized);
        await viewModel.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Equal([uncategorized.Id], viewModel.Sounds.Select(x => x.Id));

        viewModel.SelectedCategoryFilter = viewModel.CategoryFilters[0];
        viewModel.SearchText = "RARE-ORIGINAL";
        await viewModel.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Equal("Short Name", Assert.Single(viewModel.Sounds).DisplayName);
    }

    [Fact]
    public async Task SoundboardFiltersCategoriesSetsAndUncategorizedSounds()
    {
        var category = _organization.AddCategory("Voice");
        var set = _organization.AddSet("Funny");
        var categorized = AddSound("Hello", "hello.wav", category.Id);
        var uncategorized = AddSound("Pop", "pop.wav", null);
        _organization.AssignSound(categorized.Id, category.Id);
        _organization.AssignSet(categorized.Id, set.Id);
        using var library = CreateLibraryViewModel();
        var board = CreateSoundboard(library);
        await board.InitializeAsync(cancellationToken: TestContext.Current.CancellationToken);

        await board.SelectCategoryCommand.ExecuteAsync(category);
        Assert.Equal([categorized.Id], board.Sounds.Select(x => x.Sound.Id));
        await board.SelectSoundSetCommand.ExecuteAsync(set);
        Assert.Equal([categorized.Id], board.Sounds.Select(x => x.Sound.Id));
        await board.SelectUncategorizedCommand.ExecuteAsync(null);
        Assert.Equal([uncategorized.Id], board.Sounds.Select(x => x.Sound.Id));
        await board.SelectAllSoundsCommand.ExecuteAsync(null);
        Assert.Equal(2, board.Sounds.Count);
    }

    [Fact]
    public async Task SoundboardStartsDistinctRepeatedInstancesAndStopAllClearsThem()
    {
        var sound = AddSound("Laser", "laser.wav", null);
        using var library = CreateLibraryViewModel();
        var board = CreateSoundboard(library);
        await board.InitializeAsync(cancellationToken: TestContext.Current.CancellationToken);

        await board.Sounds[0].PlayCommand.ExecuteAsync(null);
        await board.Sounds[0].PlayCommand.ExecuteAsync(null);

        Assert.Equal(2, _engine.Instances.Count);
        Assert.NotEqual(_engine.Instances[0].Id, _engine.Instances[1].Id);
        Assert.Equal(2, board.ActivePlaybacks.Count);
        Assert.All(_engine.Instances, instance => Assert.Equal(sound.Volume, instance.Volume));

        board.StopAllCommand.Execute(null);
        board.RefreshPlaybackSnapshots();
        Assert.Empty(_engine.Instances);
        Assert.Empty(board.ActivePlaybacks);
    }

    [Fact]
    public async Task SoundboardReflectsPauseResumeAndIndividualStopWithoutStoppingOtherInstance()
    {
        AddSound("Pop", "pop.wav", null);
        AddSound("Bell", "bell.wav", null);
        using var library = CreateLibraryViewModel();
        var board = CreateSoundboard(library);
        await board.InitializeAsync(cancellationToken: TestContext.Current.CancellationToken);
        await board.Sounds[0].PlayCommand.ExecuteAsync(null);
        await board.Sounds[1].PlayCommand.ExecuteAsync(null);

        var first = board.ActivePlaybacks[0];
        first.PauseCommand.Execute(null);
        board.RefreshPlaybackSnapshots();
        Assert.Same(first, Assert.Single(board.ActivePlaybacks, x => x.Id == first.Id));
        Assert.Equal("Paused", first.State);
        board.ActivePlaybacks.Single(x => x.Id == first.Id).ResumeCommand.Execute(null);
        board.RefreshPlaybackSnapshots();
        board.ActivePlaybacks.Single(x => x.Id == first.Id).StopCommand.Execute(null);

        Assert.Single(_engine.Instances);
        Assert.NotEqual(first.Id, _engine.Instances[0].Id);
    }

    [Fact]
    public async Task SoundboardRemovesNaturallyCompletedPlaybackInstances()
    {
        AddSound("Short tone", "tone.wav", null);
        using var library = CreateLibraryViewModel();
        var board = CreateSoundboard(library);
        await board.InitializeAsync(cancellationToken: TestContext.Current.CancellationToken);
        await board.Sounds[0].PlayCommand.ExecuteAsync(null);
        var id = Assert.Single(board.ActivePlaybacks).Id;

        _engine.Complete(id);
        board.RefreshPlaybackSnapshots();

        Assert.Empty(board.ActivePlaybacks);
        Assert.Equal(0, board.Sounds[0].ActiveInstanceCount);
    }

    [Fact]
    public async Task SoundboardVolumeSavePersistsAndUpdatesOnlyInstancesOfThatSound()
    {
        var firstSound = AddSound("Tone", "tone.wav", null);
        var otherSound = AddSound("Pop", "pop.wav", null);
        using var library = CreateLibraryViewModel();
        var board = CreateSoundboard(library);
        await board.InitializeAsync(cancellationToken: TestContext.Current.CancellationToken);
        var firstTile = board.Sounds.Single(x => x.Sound.Id == firstSound.Id);
        await firstTile.PlayCommand.ExecuteAsync(null);
        await board.Sounds.Single(x => x.Sound.Id == otherSound.Id).PlayCommand.ExecuteAsync(null);

        firstTile.Volume = 0.2f;
        await firstTile.SaveVolumeCommand.ExecuteAsync(null);

        Assert.Equal(0.2f, _library.Sounds[firstSound.Id].Volume);
        Assert.Equal(0.2f, _engine.Instances.Single(x => x.SourcePath.EndsWith("tone.wav", StringComparison.OrdinalIgnoreCase)).Volume);
        Assert.Equal(otherSound.Volume, _engine.Instances.Single(x => x.SourcePath.EndsWith("pop.wav", StringComparison.OrdinalIgnoreCase)).Volume);
    }

    [Fact]
    public async Task DeviceRefreshPreservesEndpointIdAndDoesNotRestartRenderer()
    {
        using var library = CreateLibraryViewModel();
        _engine.Devices = [new PlaybackDevice("endpoint-a", "Old friendly name", true)];
        var board = CreateSoundboard(library);
        await board.InitializeAsync(cancellationToken: TestContext.Current.CancellationToken);
        await board.InitializeOutputAsync(null, _ => Task.CompletedTask, TestContext.Current.CancellationToken);
        var selectionsBeforeRefresh = _engine.OutputSelectionCount;

        _engine.Devices = [new PlaybackDevice("endpoint-a", "Renamed endpoint", true), new PlaybackDevice("endpoint-b", "New endpoint", true)];
        await board.RefreshOutputDevicesAsync(TestContext.Current.CancellationToken);

        Assert.Equal("endpoint-a", board.SelectedOutputEndpointId);
        Assert.Equal("Renamed endpoint", board.SelectedOutputDevice?.Name);
        Assert.Equal(2, board.OutputDevices.Count);
        Assert.True(board.IsPlaybackReady);
        Assert.Equal(selectionsBeforeRefresh, _engine.OutputSelectionCount);
    }

    [Fact]
    public async Task DeviceRefreshMarksRemovedActiveEndpointUnavailableWithoutFallback()
    {
        using var library = CreateLibraryViewModel();
        _engine.Devices = [new PlaybackDevice("endpoint-a", "Output A", true)];
        var board = CreateSoundboard(library);
        await board.InitializeAsync(cancellationToken: TestContext.Current.CancellationToken);
        await board.InitializeOutputAsync(null, _ => Task.CompletedTask, TestContext.Current.CancellationToken);

        _engine.Devices = [new PlaybackDevice("endpoint-b", "Output B", true)];
        await board.RefreshOutputDevicesAsync(TestContext.Current.CancellationToken);

        Assert.Null(board.SelectedOutputEndpointId);
        Assert.Equal("DeviceMissing", board.OutputState);
        Assert.False(board.IsPlaybackReady);
        Assert.Equal(["endpoint-b"], board.OutputDevices.Select(device => device.Id));
        Assert.Equal("endpoint-a", _engine.LastSelectedEndpoint);
    }

    [Fact]
    public async Task DeviceRefreshFailureReportsErrorAndKeepsPriorDeviceList()
    {
        using var library = CreateLibraryViewModel();
        _engine.Devices = [new PlaybackDevice("endpoint-a", "Output A", true)];
        var board = CreateSoundboard(library);
        await board.RefreshOutputDevicesAsync(TestContext.Current.CancellationToken);
        _engine.EnumerationFailure = new IOException("injected enumeration failure");

        await board.RefreshOutputDevicesAsync(TestContext.Current.CancellationToken);

        Assert.Equal("endpoint-a", Assert.Single(board.OutputDevices).Id);
        Assert.Contains("injected enumeration failure", board.ErrorMessage);
    }

    [Fact]
    public async Task DuplicateDeviceNamesAreDisambiguatedWithoutUsingIdsAsPrimaryNames()
    {
        using var library = CreateLibraryViewModel();
        _engine.Devices = [
            new PlaybackDevice("{first-123456}", "Speakers", true),
            new PlaybackDevice("{second-abcdef}", "Speakers", true)];
        var board = CreateSoundboard(library);

        await board.RefreshOutputDevicesAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, board.OutputDevices.Select(device => device.DisplayName).Distinct().Count());
        Assert.All(board.OutputDevices, device => Assert.StartsWith("Speakers · ", device.DisplayName));
        Assert.Contains("123456", board.OutputDevices[0].Id);
        Assert.DoesNotContain(board.OutputDevices[0].Id, board.OutputDevices[0].DisplayName);
    }

    [Fact]
    public async Task MissingManagedFileIsShownAndCannotBePlayedFromSoundboard()
    {
        var sound = AddSound("Missing tone", "missing.wav", null);
        _library.IntegrityErrors[sound.Id] = "The managed audio file is missing.";
        using var library = CreateLibraryViewModel();
        var board = CreateSoundboard(library);
        await board.InitializeAsync(cancellationToken: TestContext.Current.CancellationToken);
        await board.Sounds[0].PlayCommand.ExecuteAsync(null);

        Assert.False(board.Sounds[0].Sound.IsAvailable);
        Assert.Empty(_engine.Instances);
        Assert.Contains("managed audio file is missing", board.ErrorMessage);
    }

    [Fact]
    public async Task ShutdownStopsPlaybackAndBlocksNewSoundboardPlayback()
    {
        AddSound("Active tone", "active.wav", null);
        using var library = CreateLibraryViewModel();
        var board = CreateSoundboard(library);
        await board.InitializeAsync(cancellationToken: TestContext.Current.CancellationToken);
        await board.Sounds[0].PlayCommand.ExecuteAsync(null);
        Assert.Single(_engine.Instances);

        board.PrepareForShutdown();
        await board.Sounds[0].PlayCommand.ExecuteAsync(null);

        Assert.Empty(_engine.Instances);
        Assert.False(board.IsPlaybackReady);
        Assert.Equal("Stopped", board.OutputState);
    }

    [Fact]
    public async Task LibraryCommandsPersistRenameVolumeCategorySoundSetAndDelete()
    {
        var category = _organization.AddCategory("Voices");
        var set = _organization.AddSet("Pinned");
        var sound = AddSound("Old", "old.wav", null);
        using var viewModel = CreateLibraryViewModel();
        await viewModel.InitializeAsync(TestContext.Current.CancellationToken);
        viewModel.SelectSound(viewModel.Sounds.Single());

        viewModel.RenameText = "New display name";
        await viewModel.RenameSelectedCommand.ExecuteAsync(null);
        Assert.Equal("New display name", _library.Sounds[sound.Id].DisplayName);
        Assert.Equal(sound.ManagedRelativePath, _library.Sounds[sound.Id].ManagedRelativePath);

        viewModel.SelectedVolume = 0.35f;
        await viewModel.SaveVolumeCommand.ExecuteAsync(null);
        Assert.Equal(0.35f, _library.Sounds[sound.Id].Volume);

        await viewModel.AssignCategoryCommand.ExecuteAsync(viewModel.CategoryFilters.Single(x => x.Id == category.Id));
        Assert.Equal(category.Id, _organization.CategoryAssignments[sound.Id]);

        await viewModel.ReloadMembershipsAsync(TestContext.Current.CancellationToken);
        await viewModel.SoundSetMemberships.Single(x => x.SoundSet.Id == set.Id).SetMembershipAsync(true);
        Assert.Contains((sound.Id, set.Id), _organization.Memberships);

        await viewModel.DeleteSelectedCommand.ExecuteAsync(null);
        Assert.DoesNotContain(sound.Id, _library.Sounds.Keys);
    }

    [Fact]
    public async Task ImportCommandPublishesSuccessfulDuplicateAndFailureSummary()
    {
        var results = new[]
        {
            new ImportItemResult("good.wav", AddSound("Good", "good.wav", null), false, null),
            new ImportItemResult("same.wav", null, true, null, Guid.NewGuid()),
            new ImportItemResult("broken.wav", null, false, "Invalid audio header."),
        };
        _library.ImportSummary = new ImportSummary(results);
        using var viewModel = CreateLibraryViewModel();

        var summary = await viewModel.ImportFilesAsync(["good.wav", "same.wav", "broken.wav"], TestContext.Current.CancellationToken);

        Assert.NotNull(summary);
        Assert.Equal(1, viewModel.ImportedCount);
        Assert.Equal(1, viewModel.DuplicateCount);
        Assert.Equal(1, viewModel.FailedCount);
        Assert.Contains("1 added", viewModel.ImportStatus);
        Assert.False(viewModel.IsImporting);
    }

    [Fact]
    public async Task SoundboardCategoryAndSoundSetCreationRefreshesNavigationAndContents()
    {
        AddSound("Click", "click.wav", null);
        using var library = CreateLibraryViewModel();
        var board = CreateSoundboard(library);
        await board.InitializeAsync(cancellationToken: TestContext.Current.CancellationToken);
        board.NewCategoryName = "Effects";
        await board.CreateCategoryCommand.ExecuteAsync(null);
        Assert.Contains(board.Categories, x => x.Name == "Effects");

        board.NewSoundSetName = "Quick";
        await board.CreateSoundSetCommand.ExecuteAsync(null);
        Assert.Contains(board.SoundSets, x => x.Name == "Quick");
        Assert.Equal(SoundboardViewFilter.SoundSet, board.Filter);
        Assert.Empty(board.Sounds);
    }

    [Fact]
    public async Task FailedRefreshAfterCategoryDeletionIsReportedWithoutCascadingNullReference()
    {
        var category = _organization.AddCategory("Temporary");
        using var library = CreateLibraryViewModel();
        var board = CreateSoundboard(library);
        await board.InitializeAsync(cancellationToken: TestContext.Current.CancellationToken);
        await board.SelectCategoryCommand.ExecuteAsync(category);
        _organization.ThrowNextCategoryRead = new IOException("simulated category refresh failure");

        await board.DeleteCategoryCommand.ExecuteAsync(null);

        Assert.Contains("simulated category refresh failure", board.ErrorMessage);
        Assert.Null(board.SelectedCategory);
    }

    [Fact]
    public async Task FailedPlaybackIsShownAsRecoverableUiError()
    {
        AddSound("Tone", "tone.wav", null);
        using var library = CreateLibraryViewModel();
        var board = CreateSoundboard(library);
        await board.InitializeAsync(cancellationToken: TestContext.Current.CancellationToken);
        _engine.FailNextPlay = new IOException("decoder source unavailable");

        await board.Sounds[0].PlayCommand.ExecuteAsync(null);

        Assert.Contains("decoder source unavailable", board.ErrorMessage);
        Assert.Empty(_engine.Instances);
    }

    [Fact]
    public async Task NullSelectionCommandsAreSafeNoOps()
    {
        using var library = CreateLibraryViewModel();
        var board = CreateSoundboard(library);
        await board.InitializeAsync(cancellationToken: TestContext.Current.CancellationToken);
        await board.SelectCategoryCommand.ExecuteAsync(null);
        await board.SelectSoundSetCommand.ExecuteAsync(null);
        await library.AssignCategoryCommand.ExecuteAsync(null);
        await library.PlaySelectedCommand.ExecuteAsync(null);
        await library.DeleteSelectedCommand.ExecuteAsync(null);

        Assert.Empty(board.Sounds);
        Assert.Null(library.SelectedSound);
    }

    [Fact]
    public async Task SpeedAndPitchControlsPreviewSaveResetAndPropagateToSoundboardPlayback()
    {
        var token = TestContext.Current.CancellationToken;
        var sound = AddSound("Horn", "horn.wav", null);
        using var library = CreateLibraryViewModel();
        var board = CreateSoundboard(library);
        library.LibraryChanged = async () => await board.RefreshSoundsAsync(token);

        await library.InitializeAsync(token);
        await board.InitializeAsync(cancellationToken: token);
        library.SelectSound(sound);

        Assert.Equal(1.0f, library.SelectedPlaybackSpeed);
        Assert.Equal(0.0f, library.SelectedPitchSemitones);
        Assert.Equal("1.00×", library.SelectedSpeedText);
        Assert.Equal("0 st", library.SelectedPitchText);
        Assert.Equal("0:01", library.AdjustedDurationText);

        // Live slider changes preview immediately before saving
        library.SelectedPlaybackSpeed = 0.5f;
        library.SelectedPitchSemitones = 5.0f;
        Assert.Equal("0.50×", library.SelectedSpeedText);
        Assert.Equal("+5 st", library.SelectedPitchText);
        Assert.Equal("0:02", library.AdjustedDurationText);

        await library.PlaySelectedCommand.ExecuteAsync(null);
        Assert.Equal(0.5f, _engine.LastPlaybackSpeed);
        Assert.Equal(5.0f, _engine.LastPitchSemitones);

        // Saving updates persistence and propagates to Soundboard tile & tile playback
        await library.SaveAudioAdjustmentsCommand.ExecuteAsync(null);
        Assert.Equal(0.5f, _library.Sounds[sound.Id].PlaybackSpeed);
        Assert.Equal(5.0f, _library.Sounds[sound.Id].PitchSemitones);

        var tile = Assert.Single(board.Sounds);
        Assert.True(tile.HasAudioAdjustments);
        Assert.Equal("0.50× · +5 st", tile.AudioAdjustmentText);

        _engine.StopAll();
        await tile.PlayCommand.ExecuteAsync(null);
        Assert.Equal(0.5f, _engine.LastPlaybackSpeed);
        Assert.Equal(5.0f, _engine.LastPitchSemitones);
        var activeRow = Assert.Single(board.ActivePlaybacks);
        Assert.Contains("0.50× · +5 st", activeRow.StateDisplay);

        // Individual resets and full reset restore defaults cleanly
        await library.ResetSpeedCommand.ExecuteAsync(null);
        Assert.Equal(1.0f, _library.Sounds[sound.Id].PlaybackSpeed);
        Assert.Equal(5.0f, _library.Sounds[sound.Id].PitchSemitones);

        await library.ResetPitchCommand.ExecuteAsync(null);
        Assert.Equal(0.0f, _library.Sounds[sound.Id].PitchSemitones);

        library.SelectedPlaybackSpeed = 1.75f;
        library.SelectedPitchSemitones = -4.0f;
        await library.SaveAudioAdjustmentsCommand.ExecuteAsync(null);
        await library.ResetAudioAdjustmentsCommand.ExecuteAsync(null);
        Assert.Equal(1.0f, library.SelectedPlaybackSpeed);
        Assert.Equal(0.0f, library.SelectedPitchSemitones);
        Assert.False(Assert.Single(board.Sounds).HasAudioAdjustments);
    }

    [Fact]
    public async Task ReverbAndDelayPresetsPreviewSaveAndIndependentResetsPreservePitchAndSpeed()
    {
        var token = TestContext.Current.CancellationToken;
        var sound = AddSound("Bell", "bell.wav", null);
        using var library = CreateLibraryViewModel();
        var board = CreateSoundboard(library);
        library.LibraryChanged = async () => await board.RefreshSoundsAsync(token);

        await library.InitializeAsync(token);
        await board.InitializeAsync(cancellationToken: token);
        library.SelectSound(sound);

        // Set pitch & speed first to ensure effects operations do not alter them
        library.SelectedPlaybackSpeed = 1.25f;
        library.SelectedPitchSemitones = -2.0f;
        await library.SaveAudioAdjustmentsCommand.ExecuteAsync(null);

        // Selecting presets configures both effects and enables them
        library.SelectedReverbPreset = library.ReverbPresets.First(p => p.Preset == ReverbPreset.Cathedral);
        library.SelectedDelayPreset = library.DelayPresets.First(p => p.Preset == DelayPreset.LongEcho);
        Assert.True(library.IsReverbEnabled);
        Assert.True(library.IsDelayEnabled);
        Assert.Equal(1.80f, library.ReverbRoomSize, 2);
        Assert.Equal(500.0f, library.DelayMilliseconds, 1);

        // Unsaved preview forwards live effect settings to engine
        await library.PlaySelectedCommand.ExecuteAsync(null);
        Assert.True(_engine.LastEffects.ReverbEnabled);
        Assert.True(_engine.LastEffects.DelayEnabled);
        Assert.Equal(1.80f, _engine.LastEffects.ReverbRoomSize, 2);

        // Saving updates persistence and Soundboard badge
        await library.SaveEffectsCommand.ExecuteAsync(null);
        Assert.True(_library.Sounds[sound.Id].Effects.IsReverbActive);
        Assert.True(_library.Sounds[sound.Id].Effects.IsDelayActive);
        var tile = Assert.Single(board.Sounds);
        Assert.Contains("Reverb", tile.AudioAdjustmentText);
        Assert.Contains("Echo", tile.AudioAdjustmentText);

        // Individual Reverb reset keeps Delay + Pitch/Speed intact
        await library.ResetReverbCommand.ExecuteAsync(null);
        Assert.False(_library.Sounds[sound.Id].Effects.ReverbEnabled);
        Assert.True(_library.Sounds[sound.Id].Effects.DelayEnabled);
        Assert.Equal(1.25f, _library.Sounds[sound.Id].PlaybackSpeed);
        Assert.Equal(-2.0f, _library.Sounds[sound.Id].PitchSemitones);

        // Reset all effects clears Delay without touching Pitch/Speed
        await library.ResetEffectsCommand.ExecuteAsync(null);
        Assert.Equal(SoundAudioEffects.Default, _library.Sounds[sound.Id].Effects);
        Assert.Equal(1.25f, _library.Sounds[sound.Id].PlaybackSpeed);
        Assert.Equal(-2.0f, _library.Sounds[sound.Id].PitchSemitones);
    }

    [Fact]
    public async Task DistortionTypesPresetsBitcrusherVisibilityPreviewSaveAndResetWorkEndToEnd()
    {
        var token = TestContext.Current.CancellationToken;
        var sound = AddSound("Laser", "laser.wav", null);
        using var library = CreateLibraryViewModel();
        var board = CreateSoundboard(library);
        library.LibraryChanged = async () => await board.RefreshSoundsAsync(token);

        await library.InitializeAsync(token);
        await board.InitializeAsync(cancellationToken: token);
        library.SelectSound(sound);

        // Save Pitch/Speed first so subsequent unsaved effects selections stay intact prior to SaveEffects
        library.SelectedPlaybackSpeed = 1.15f;
        library.SelectedPitchSemitones = 3.0f;
        await library.SaveAudioAdjustmentsCommand.ExecuteAsync(null);

        // Selecting Retro Bitcrusher enables Distortion, switches type to Bitcrusher, and shows Bitcrusher parameters
        library.SelectedDistortionPreset = library.DistortionPresets.First(p => p.Preset == DistortionPreset.RetroBitcrusher);
        Assert.True(library.IsDistortionEnabled);
        Assert.True(library.IsBitcrusherSelected);
        Assert.Equal(DistortionType.Bitcrusher, library.SelectedDistortionType?.Type);
        Assert.Equal(8, library.BitcrusherBitDepth);
        Assert.Equal(12000.0f, library.BitcrusherSampleRate, 1);

        // Unsaved preview forwards Bitcrusher settings to playback engine
        await library.PlaySelectedCommand.ExecuteAsync(null);
        Assert.True(_engine.LastEffects.DistortionEnabled);
        Assert.Equal(DistortionType.Bitcrusher, _engine.LastEffects.DistortionType);

        // Also enable Reverb so we verify independent ResetDistortion leaves Reverb, Speed, and Pitch intact
        library.SelectedReverbPreset = library.ReverbPresets.First(p => p.Preset == ReverbPreset.SmallRoom);
        await library.SaveEffectsCommand.ExecuteAsync(null);

        Assert.True(_library.Sounds[sound.Id].Effects.IsDistortionActive);
        Assert.Contains("Bitcrusher", Assert.Single(board.Sounds).AudioAdjustmentText);

        // Switching to SoftClip hides Bitcrusher-only sliders and updates badge on save
        library.SelectedDistortionPreset = library.DistortionPresets.First(p => p.Preset == DistortionPreset.TapeSaturation);
        Assert.False(library.IsBitcrusherSelected);
        await library.SaveEffectsCommand.ExecuteAsync(null);
        Assert.Contains("Distortion", Assert.Single(board.Sounds).AudioAdjustmentText);

        // Independent ResetDistortion preserves Reverb, Speed, and Pitch
        await library.ResetDistortionCommand.ExecuteAsync(null);
        Assert.False(_library.Sounds[sound.Id].Effects.DistortionEnabled);
        Assert.True(_library.Sounds[sound.Id].Effects.ReverbEnabled);
        Assert.Equal(1.15f, _library.Sounds[sound.Id].PlaybackSpeed);
        Assert.Equal(3.0f, _library.Sounds[sound.Id].PitchSemitones);
    }

    private AudioLibraryViewModel CreateLibraryViewModel()
    {
        return new AudioLibraryViewModel(_library, _organization, _engine, _files);
    }

    private SoundboardViewModel CreateSoundboard(AudioLibraryViewModel library)
    {
        var board = new SoundboardViewModel(_library, _organization, _engine, _files, library, _ => { });
        board.IsPlaybackReady = true;
        return board;
    }

    private Sound AddSound(string name, string path, Guid? categoryId)
    {
        var sound = new Sound(Guid.NewGuid(), name, Path.Combine("Library", path), path, Guid.NewGuid().ToString("N"),
            "WAV", 1000, 48000, 2, 1024, categoryId, 0.8f, 0, DateTimeOffset.UtcNow);
        _library.Sounds.Add(sound.Id, sound);
        return sound;
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private sealed class FakeLibrary : ISoundLibrary
    {
        public Dictionary<Guid, Sound> Sounds { get; } = [];
        public Dictionary<Guid, string> IntegrityErrors { get; } = [];
        public ImportSummary? ImportSummary { get; set; }

        public Task<IReadOnlyList<Sound>> SearchAsync(string? query, Guid? categoryId = null, Guid? collectionId = null, CancellationToken cancellationToken = default)
        {
            IEnumerable<Sound> result = Sounds.Values;
            if (!string.IsNullOrWhiteSpace(query)) result = result.Where(sound => sound.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) || sound.OriginalFileName.Contains(query, StringComparison.OrdinalIgnoreCase));
            if (categoryId is Guid category) result = result.Where(sound => sound.CategoryId == category);
            if (collectionId is Guid set) result = result.Where(sound => _sets.Contains((sound.Id, set)));
            return Task.FromResult<IReadOnlyList<Sound>>(result.ToArray());
        }

        private readonly HashSet<(Guid Sound, Guid Set)> _sets = [];
        public void SetCategory(Guid id, Guid? categoryId) { if (Sounds.TryGetValue(id, out var sound)) Sounds[id] = sound with { CategoryId = categoryId }; }
        public void AssignSet(Guid soundId, Guid setId) => _sets.Add((soundId, setId));
        public Task<ImportSummary> ImportAsync(IEnumerable<string> paths, IProgress<ImportItemResult>? progress = null, CancellationToken cancellationToken = default) => Task.FromResult(ImportSummary ?? new ImportSummary([]));
        public Task<IReadOnlyList<ManagedSoundIntegrity>> CheckIntegrityAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ManagedSoundIntegrity>>(Sounds.Keys.Select(id => new ManagedSoundIntegrity(id, !IntegrityErrors.TryGetValue(id, out _), IntegrityErrors.GetValueOrDefault(id))).ToArray());
        public Task RenameAsync(Guid id, string name, CancellationToken cancellationToken = default) { Sounds[id] = Sounds[id] with { DisplayName = name }; return Task.CompletedTask; }
        public Task SetVolumeAsync(Guid id, float volume, CancellationToken cancellationToken = default) { Sounds[id] = Sounds[id] with { Volume = volume }; return Task.CompletedTask; }
        public Task SetPlaybackSpeedAsync(Guid id, float playbackSpeed, CancellationToken cancellationToken = default) { Sounds[id] = Sounds[id] with { PlaybackSpeed = SoundProcessingDefaults.ClampPlaybackSpeed(playbackSpeed) }; return Task.CompletedTask; }
        public Task SetPitchSemitonesAsync(Guid id, float pitchSemitones, CancellationToken cancellationToken = default) { Sounds[id] = Sounds[id] with { PitchSemitones = SoundProcessingDefaults.ClampPitchSemitones(pitchSemitones) }; return Task.CompletedTask; }
        public Task SetAudioAdjustmentsAsync(Guid id, float playbackSpeed, float pitchSemitones, CancellationToken cancellationToken = default) { Sounds[id] = Sounds[id] with { PlaybackSpeed = SoundProcessingDefaults.ClampPlaybackSpeed(playbackSpeed), PitchSemitones = SoundProcessingDefaults.ClampPitchSemitones(pitchSemitones) }; return Task.CompletedTask; }
        public Task ResetAudioAdjustmentsAsync(Guid id, CancellationToken cancellationToken = default) => SetAudioAdjustmentsAsync(id, SoundProcessingDefaults.DefaultPlaybackSpeed, SoundProcessingDefaults.DefaultPitchSemitones, cancellationToken);
        public Task SetEffectsAsync(Guid id, SoundAudioEffects effects, CancellationToken cancellationToken = default) { Sounds[id] = Sounds[id] with { Effects = effects.Normalize() }; return Task.CompletedTask; }
        public Task ResetEffectsAsync(Guid id, CancellationToken cancellationToken = default) => SetEffectsAsync(id, SoundAudioEffects.Default, cancellationToken);
        public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default) { Sounds.Remove(id); return Task.CompletedTask; }
    }

    private sealed class FakeOrganization : ISoundOrganizationService
    {
        private readonly List<Category> _categories = [];
        private readonly List<SoundSet> _soundSets = [];
        private readonly HashSet<(Guid Sound, Guid Set)> _memberships = [];
        public Dictionary<Guid, Guid?> CategoryAssignments { get; } = [];
        public HashSet<(Guid Sound, Guid Set)> Memberships => _memberships;
        public Exception? ThrowNextCategoryRead { get; set; }
        public Category AddCategory(string name) { var value = new Category(Guid.NewGuid(), name, _categories.Count, DateTimeOffset.UtcNow); _categories.Add(value); return value; }
        public SoundSet AddSet(string name) { var value = new SoundSet(Guid.NewGuid(), name, null, _soundSets.Count, DateTimeOffset.UtcNow); _soundSets.Add(value); return value; }
        public void AssignSound(Guid id, Guid? categoryId) { CategoryAssignments[id] = categoryId; _library.SetCategory(id, categoryId); }
        public void AssignSet(Guid soundId, Guid setId) { _memberships.Add((soundId, setId)); _library.AssignSet(soundId, setId); }

        public Task<Category> CreateCategoryAsync(string name, int displayOrder = 0, CancellationToken cancellationToken = default) { var item = AddCategory(name); return Task.FromResult(item); }
        public Task RenameCategoryAsync(Guid id, string name, CancellationToken cancellationToken = default) { var i = _categories.FindIndex(x => x.Id == id); _categories[i] = _categories[i] with { Name = name }; return Task.CompletedTask; }
        public Task DeleteCategoryAsync(Guid id, CancellationToken cancellationToken = default) { _categories.RemoveAll(x => x.Id == id); foreach (var key in CategoryAssignments.Where(x => x.Value == id).Select(x => x.Key).ToArray()) CategoryAssignments[key] = null; return Task.CompletedTask; }
        public Task<IReadOnlyList<Category>> GetCategoriesAsync(CancellationToken cancellationToken = default) { if (ThrowNextCategoryRead is { } exception) { ThrowNextCategoryRead = null; throw exception; } return Task.FromResult<IReadOnlyList<Category>>(_categories.ToArray()); }
        public Task<Category> GetCategoryAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(_categories.Single(x => x.Id == id));
        public Task ReorderCategoriesAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken = default) => Task.CompletedTask;
        private readonly FakeLibrary _library;
        public FakeOrganization(FakeLibrary library) => _library = library;
        public Task AssignSoundToCategoryAsync(Guid soundId, Guid categoryId, CancellationToken cancellationToken = default) { CategoryAssignments[soundId] = categoryId; _library.SetCategory(soundId, categoryId); return Task.CompletedTask; }
        public Task RemoveSoundFromCategoryAsync(Guid soundId, CancellationToken cancellationToken = default) { CategoryAssignments[soundId] = null; _library.SetCategory(soundId, null); return Task.CompletedTask; }
        public Task<IReadOnlyList<Sound>> GetSoundsByCategoryAsync(Guid categoryId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Sound>>(_library.Sounds.Values.Where(x => x.CategoryId == categoryId).ToArray());
        public Task<SoundSet> CreateSoundSetAsync(string name, string? description = null, int displayOrder = 0, CancellationToken cancellationToken = default) => Task.FromResult(AddSet(name));
        public Task RenameSoundSetAsync(Guid id, string name, CancellationToken cancellationToken = default) { var i = _soundSets.FindIndex(x => x.Id == id); _soundSets[i] = _soundSets[i] with { Name = name }; return Task.CompletedTask; }
        public Task DeleteSoundSetAsync(Guid id, CancellationToken cancellationToken = default) { _soundSets.RemoveAll(x => x.Id == id); _memberships.RemoveWhere(x => x.Set == id); return Task.CompletedTask; }
        public Task<IReadOnlyList<SoundSet>> GetSoundSetsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<SoundSet>>(_soundSets.ToArray());
        public Task<SoundSet> GetSoundSetAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(_soundSets.Single(x => x.Id == id));
        public Task ReorderSoundSetsAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddSoundToSetAsync(Guid soundId, Guid soundSetId, CancellationToken cancellationToken = default) { _memberships.Add((soundId, soundSetId)); _library.AssignSet(soundId, soundSetId); return Task.CompletedTask; }
        public Task RemoveSoundFromSetAsync(Guid soundId, Guid soundSetId, CancellationToken cancellationToken = default) { _memberships.Remove((soundId, soundSetId)); return Task.CompletedTask; }
        public Task<IReadOnlyList<Sound>> GetSoundsInSetAsync(Guid soundSetId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Sound>>(_memberships.Where(x => x.Set == soundSetId).Select(x => _library.Sounds.GetValueOrDefault(x.Sound)).Where(x => x is not null).Cast<Sound>().ToArray());
    }

    private sealed class FakeEngine : IAudioPlaybackEngine
    {
        private readonly List<PlaybackInstance> _instances = [];
        public IReadOnlyList<PlaybackDevice> Devices { get; set; } = [new PlaybackDevice("fake", "Fake Output", true)];
        public Exception? EnumerationFailure { get; set; }
        public int OutputSelectionCount { get; private set; }
        public string? LastSelectedEndpoint { get; private set; }
        public Exception? FailNextPlay { get; set; }
        public float MasterVolume { get; private set; } = 1;
        public SoundboardOutputMode OutputMode { get; set; } = SoundboardOutputMode.Both;
        public IReadOnlyList<PlaybackInstance> Instances => _instances.ToArray();
        public Task<IReadOnlyList<PlaybackDevice>> GetOutputDevicesAsync(CancellationToken cancellationToken = default) => EnumerationFailure is null ? Task.FromResult(Devices) : Task.FromException<IReadOnlyList<PlaybackDevice>>(EnumerationFailure);
        public Task<PlaybackDevice?> GetDefaultOutputDeviceAsync(CancellationToken cancellationToken = default) => Task.FromResult(Devices.Count == 0 ? null : Devices[0]);
        public Task SelectOutputDeviceAsync(string endpointId, CancellationToken cancellationToken = default) { OutputSelectionCount++; LastSelectedEndpoint = endpointId; return Task.CompletedTask; }
        public float LastPlaybackSpeed { get; private set; } = SoundProcessingDefaults.DefaultPlaybackSpeed;
        public float LastPitchSemitones { get; private set; } = SoundProcessingDefaults.DefaultPitchSemitones;
        public SoundAudioEffects LastEffects { get; private set; } = SoundAudioEffects.Default;
        public Task<Guid> PlayAsync(string path, float volume = 1, CancellationToken cancellationToken = default) =>
            PlayAsync(path, volume, SoundProcessingDefaults.DefaultPlaybackSpeed, SoundProcessingDefaults.DefaultPitchSemitones, null, cancellationToken);
        public Task<Guid> PlayAsync(string path, float volume, float playbackSpeed, float pitchSemitones, CancellationToken cancellationToken = default) =>
            PlayAsync(path, volume, playbackSpeed, pitchSemitones, null, cancellationToken);
        public Task<Guid> PlayAsync(string path, float volume, float playbackSpeed, float pitchSemitones, SoundAudioEffects? effects, CancellationToken cancellationToken = default)
        {
            if (FailNextPlay is { } exception) { FailNextPlay = null; throw exception; }
            LastPlaybackSpeed = playbackSpeed;
            LastPitchSemitones = pitchSemitones;
            LastEffects = (effects ?? SoundAudioEffects.Default).Normalize();
            var id = Guid.NewGuid();
            _instances.Add(new(id, path, ClipPlaybackState.Playing, volume, playbackSpeed, pitchSemitones, LastEffects));
            return Task.FromResult(id);
        }
        public void Pause(Guid id) => Update(id, state: ClipPlaybackState.Paused);
        public void ResumePlayback(Guid id) => Update(id, state: ClipPlaybackState.Playing);
        public void StopPlayback(Guid id) => _instances.RemoveAll(x => x.Id == id);
        public void StopAll() => _instances.Clear();
        public void SetClipVolume(Guid id, float volume) => Update(id, volume: volume);
        public void SetMasterVolume(float volume) => MasterVolume = volume;
        private void Update(Guid id, ClipPlaybackState? state = null, float? volume = null) { var i = _instances.FindIndex(x => x.Id == id); if (i >= 0) _instances[i] = _instances[i] with { State = state ?? _instances[i].State, Volume = volume ?? _instances[i].Volume }; }
        public ValueTask DisposeAsync() { _instances.Clear(); return ValueTask.CompletedTask; }
        public void Complete(Guid id) => _instances.RemoveAll(x => x.Id == id);
    }
}
