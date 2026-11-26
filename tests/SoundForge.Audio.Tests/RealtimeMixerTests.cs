using SoundForge.Audio.Playback; using Xunit;
namespace SoundForge.Audio.Tests;
public sealed class RealtimeMixerTests
{
    [Fact] public void MixesMultipleSourcesAndLimitsOutput() { var m = new RealtimeMixer(); var a=Guid.NewGuid(); var b=Guid.NewGuid(); m.Add(a,new([.8f,.8f],48000,2),1); m.Add(b,new([.8f,.8f],48000,2),1); var output=new float[2]; m.Read(output); Assert.Equal(1, output[0]); Assert.Equal(1, output[1]); }
    [Fact] public void PauseResumeAndStopAreIndependent() { var m=new RealtimeMixer(); var a=Guid.NewGuid(); var b=Guid.NewGuid(); m.Add(a,new([.5f,.5f,.5f,.5f],48000,2),1);m.Add(b,new([.25f,.25f,.25f,.25f],48000,2),1);m.Pause(a);var first=new float[2];m.Read(first);Assert.Equal(.25f,first[0]);m.Resume(a);m.Stop(b);var second=new float[2];m.Read(second);Assert.Equal(.5f,second[0]); }
    [Fact] public void MasterAndClipGainApply() { var m=new RealtimeMixer();m.SetMasterVolume(.5f);m.Add(Guid.NewGuid(),new([1f,1f],48000,2),.5f);var output=new float[2];m.Read(output);Assert.Equal(.25f,output[0]); }
}
