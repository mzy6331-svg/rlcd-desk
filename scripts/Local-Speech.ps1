$ErrorActionPreference = 'Stop'
try {
    Add-Type -AssemblyName System.Speech
    $encoded = [Console]::In.ReadToEnd().Trim()
    $text = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($encoded))
    if ([string]::IsNullOrWhiteSpace($text) -or $text.Length -gt 6000) { throw 'Invalid speech text' }
    $synth = [System.Speech.Synthesis.SpeechSynthesizer]::new()
    $audio = [IO.MemoryStream]::new()
    try {
        $synth.SelectVoice('Microsoft Huihui Desktop')
        $format = [System.Speech.AudioFormat.SpeechAudioFormatInfo]::new(24000, [System.Speech.AudioFormat.AudioBitsPerSample]::Sixteen, [System.Speech.AudioFormat.AudioChannel]::Mono)
        $synth.SetOutputToAudioStream($audio, $format)
        $synth.Speak($text)
        $synth.SetOutputToNull()
        $bytes = $audio.ToArray()
        if ($bytes.Length -eq 0 -or $bytes.Length -gt 4320000) { throw 'Invalid speech audio' }
        $stdout = [Console]::OpenStandardOutput()
        $stdout.Write($bytes, 0, $bytes.Length)
        $stdout.Flush()
    } finally { $synth.Dispose(); $audio.Dispose() }
} catch {
    [Console]::Error.WriteLine('Local Chinese speech synthesis failed.')
    exit 1
}
