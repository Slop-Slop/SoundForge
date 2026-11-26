using SoundForge.Core.Models;
namespace SoundForge.Core.Interfaces;
public interface IAudioFileInspector { Task<AudioFileInfo> InspectAsync(string path,CancellationToken cancellationToken=default); }
