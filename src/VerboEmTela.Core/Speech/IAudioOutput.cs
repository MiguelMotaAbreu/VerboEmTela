namespace VerboEmTela.Core.Speech;

public interface IAudioOutput
{
    Task PlayAsync(SynthesizedSpeech speech, CancellationToken cancellationToken = default);

    // Outputs that can observe the start call onStarted once, after starting playback and before completion.
    Task PlayAsync(SynthesizedSpeech speech, CancellationToken cancellationToken, Action onStarted) =>
        PlayAsync(speech, cancellationToken);
}
