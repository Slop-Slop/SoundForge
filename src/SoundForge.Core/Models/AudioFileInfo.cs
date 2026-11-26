namespace SoundForge.Core.Models;
public sealed record AudioFileInfo(string Format,int SampleRate,int ChannelCount,long? DurationMilliseconds);
