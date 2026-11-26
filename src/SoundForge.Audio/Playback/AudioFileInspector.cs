using SoundForge.Core.Interfaces;
using SoundForge.Core.Models;
namespace SoundForge.Audio.Playback;
public sealed class AudioFileInspector(IAudioDecoder decoder) : IAudioFileInspector
{
    public Task<AudioFileInfo> InspectAsync(string path, CancellationToken cancellationToken = default) =>
        decoder.InspectAsync(path, cancellationToken);
}
