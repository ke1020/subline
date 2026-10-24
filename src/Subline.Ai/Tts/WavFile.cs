using System.Buffers.Binary;
using System.Text;

namespace Subline.Ai.Tts;

/// <summary>一段未压缩 PCM 音频。</summary>
public sealed record WavAudio(int SampleRate, int Channels, int BitsPerSample, byte[] Pcm)
{
    public int BlockAlign => Math.Max(1, Channels * BitsPerSample / 8);

    public TimeSpan Duration => TimeSpan.FromSeconds((double)Pcm.Length / BlockAlign / SampleRate);
}

/// <summary>
/// 最小 WAV 读写：只处理 crispasr 输出的 16-bit PCM（24 kHz mono），
/// 用于测量每句时长并按字幕时间轴拼接成完整配音。
/// </summary>
public static class WavFile
{
    public const int DefaultSampleRate = 24000;
    public const int DefaultChannels = 1;
    public const int DefaultBitsPerSample = 16;

    public static WavAudio Read(string path)
    {
        using var stream = File.OpenRead(path);
        using var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: false);

        if (new string(reader.ReadChars(4)) != "RIFF")
        {
            throw new InvalidDataException($"不是有效的 WAV 文件：{path}");
        }

        reader.ReadInt32();
        if (new string(reader.ReadChars(4)) != "WAVE")
        {
            throw new InvalidDataException($"不是有效的 WAV 文件：{path}");
        }

        var sampleRate = DefaultSampleRate;
        var channels = DefaultChannels;
        var bits = DefaultBitsPerSample;
        byte[]? pcm = null;

        while (stream.Position + 8 <= stream.Length)
        {
            var chunkId = new string(reader.ReadChars(4));
            var chunkSize = reader.ReadInt32();
            var next = stream.Position + chunkSize + (chunkSize % 2);

            switch (chunkId)
            {
                case "fmt ":
                    var format = reader.ReadInt16();
                    channels = reader.ReadInt16();
                    sampleRate = reader.ReadInt32();
                    reader.ReadInt32();
                    reader.ReadInt16();
                    bits = reader.ReadInt16();
                    if (format != 1)
                    {
                        throw new NotSupportedException($"仅支持 PCM WAV，收到格式 {format}：{path}");
                    }

                    break;

                case "data":
                    var available = (int)Math.Min(chunkSize, stream.Length - stream.Position);
                    pcm = reader.ReadBytes(available);
                    break;
            }

            if (next > stream.Length)
            {
                break;
            }

            stream.Position = next;
        }

        if (pcm is null)
        {
            throw new InvalidDataException($"WAV 缺少 data 块：{path}");
        }

        if (bits != DefaultBitsPerSample)
        {
            throw new NotSupportedException($"仅支持 16-bit PCM，收到 {bits}-bit：{path}");
        }

        return new WavAudio(sampleRate, channels, bits, pcm);
    }

    public static void Write(string path, WavAudio audio)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: false);

        writer.Write("RIFF"u8);
        writer.Write(36 + audio.Pcm.Length);
        writer.Write("WAVE"u8);

        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)audio.Channels);
        writer.Write(audio.SampleRate);
        writer.Write(audio.SampleRate * audio.BlockAlign);
        writer.Write((short)audio.BlockAlign);
        writer.Write((short)audio.BitsPerSample);

        writer.Write("data"u8);
        writer.Write(audio.Pcm.Length);
        writer.Write(audio.Pcm);
    }

    /// <summary>按时间轴把多段音频写成一个文件，空隙补静音，超出总长的部分截断。</summary>
    public static void WriteTimeline(string path, IReadOnlyList<(WavAudio Audio, TimeSpan Start)> placements,
        TimeSpan totalDuration)
    {
        var format = placements.Count > 0
            ? placements[0].Audio
            : new WavAudio(DefaultSampleRate, DefaultChannels, DefaultBitsPerSample, Array.Empty<byte>());

        var blockAlign = format.BlockAlign;
        var frames = Math.Max(1L, (long)Math.Ceiling(totalDuration.TotalSeconds * format.SampleRate));
        var buffer = new byte[frames * blockAlign];

        foreach (var (audio, start) in placements)
        {
            if (audio.SampleRate != format.SampleRate
                || audio.Channels != format.Channels
                || audio.BitsPerSample != format.BitsPerSample)
            {
                throw new NotSupportedException("配音片段采样格式不一致，无法拼接。");
            }

            var offsetFrames = Math.Max(0L, (long)Math.Round(start.TotalSeconds * format.SampleRate));
            var offsetBytes = offsetFrames * blockAlign;
            if (offsetBytes >= buffer.Length)
            {
                continue;
            }

            var length = (int)Math.Min(audio.Pcm.Length, buffer.Length - offsetBytes);
            length -= length % blockAlign;
            if (length <= 0)
            {
                continue;
            }

            Array.Copy(audio.Pcm, 0, buffer, offsetBytes, length);
        }

        Write(path, format with { Pcm = buffer });
    }

    public static void WriteSilence(string path, TimeSpan duration, int sampleRate = DefaultSampleRate,
        int channels = DefaultChannels, int bits = DefaultBitsPerSample)
    {
        var blockAlign = channels * bits / 8;
        var frames = Math.Max(1, (int)Math.Ceiling(duration.TotalSeconds * sampleRate));
        Write(path, new WavAudio(sampleRate, channels, bits, new byte[frames * blockAlign]));
    }
}
