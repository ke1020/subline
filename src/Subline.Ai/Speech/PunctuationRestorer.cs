using System.Runtime.InteropServices;
using System.Text;
using Subline.Core;

namespace Subline.Ai.Speech;

public sealed class PunctuationRestorer : IDisposable
{

    private static readonly char[] CjkSentenceEndChars = { '。', '？', '！', '…' };
    private static readonly char[] LatinSentenceEndChars = { '.', '?', '!' };
    private static readonly string[] LatinAbbreviations =
    {
        "mr", "mrs", "ms", "dr", "prof", "sr", "jr", "st", "vs", "etc"
    };

    private static readonly char[] AllPunctuation =
    {
        '，', '。', '？', '！', '、', '；', '：', '…',
        ',', '.', '?', '!', ';', ':'
    };

    private readonly object _gate = new();
    private readonly PunctuationOptions _options;
    private IntPtr _handle;
    private bool _attempted;


    public PunctuationRestorer(PunctuationOptions options)
    {
        _options = options;
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_options.ModelPath);

    public bool ModelFileExists => ResolveModelPath(_options.ModelPath) is not null;

    public static bool HasModelFile(string? path) => ResolveModelPath(path) is not null;

    public bool WriteToText
    {
        get => _options.WriteToText;
        set => _options.WriteToText = value;
    }

    public IReadOnlyList<RecognizedSegment> Restore(IReadOnlyList<RecognizedSegment> segments, string? language,
        bool? writeToText = null)
    {
        if (segments.Count == 0 || !IsConfigured)
        {
            return segments;
        }

        lock (_gate)
        {
            if (!EnsureHandle())
            {
                return segments;
            }
        }

        var latin = IsLatin(segments, language);
        var write = writeToText ?? _options.WriteToText;
        var restored = new List<RecognizedSegment>(segments.Count);

        for (var i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            var input = StripPunctuation(segment.Text, latin).Trim();
            var punctuated = AddPunctuation(input);
            if (string.IsNullOrWhiteSpace(punctuated))
            {
                restored.Add(segment);
                continue;
            }

            var chunks = SplitChunks(punctuated, latin);
            if (chunks.Count == 0)
            {
                restored.Add(segment);
                continue;
            }

            AppendChunks(restored, segment, chunks, write, latin);
        }

        return restored;
    }

    /// <summary>
    /// ASR 模型自带标点时只做分句、断行和可选的标点剥离，不加载外部标点模型。
    /// </summary>
    public IReadOnlyList<RecognizedSegment> ProcessNative(IReadOnlyList<RecognizedSegment> segments,
        string? language, bool? writeToText = null)
    {
        if (segments.Count == 0)
        {
            return segments;
        }

        var latin = IsLatin(segments, language);
        var write = writeToText ?? _options.WriteToText;
        var processed = new List<RecognizedSegment>(segments.Count);

        foreach (var segment in segments)
        {
            if (string.IsNullOrWhiteSpace(segment.Text))
            {
                processed.Add(segment);
                continue;
            }

            var chunks = SplitChunks(segment.Text, latin);
            if (chunks.Count == 0)
            {
                processed.Add(segment);
                continue;
            }

            AppendChunks(processed, segment, chunks, write, latin);
        }

        return processed;
    }

    public void Reset()
    {
        lock (_gate)
        {
            if (_handle != IntPtr.Zero)
            {
                Native.Destroy(_handle);
                _handle = IntPtr.Zero;
            }

            _attempted = false;

        }
    }

    public void Dispose() => Reset();

    private void AppendChunks(List<RecognizedSegment> target, RecognizedSegment source,
        IReadOnlyList<(string Text, bool EndsSentence)> chunks, bool write, bool latin)
    {
        var weights = new int[chunks.Count];
        var totalWeight = 0;
        for (var i = 0; i < chunks.Count; i++)
        {
            weights[i] = Math.Max(1, StripPunctuation(chunks[i].Text, latin).Trim().Length);
            totalWeight += weights[i];
        }

        var duration = Math.Max(0.1, source.EndSeconds - source.StartSeconds);
        var cursor = source.StartSeconds;

        for (var i = 0; i < chunks.Count; i++)
        {
            var text = write ? NormalizeForOutput(chunks[i].Text, latin) : StripPunctuation(chunks[i].Text, latin);
            text = text.Trim();
            if (text.Length == 0)
            {
                continue;
            }

            double end;
            if (i == chunks.Count - 1)
            {
                end = Math.Max(cursor + 0.1, source.EndSeconds);
            }
            else
            {
                end = cursor + duration * weights[i] / totalWeight;
                if (end <= cursor)
                {
                    end = cursor + 0.1;
                }
            }

            target.Add(new RecognizedSegment(cursor, end, text, chunks[i].EndsSentence));
            cursor = end;
        }
    }

    private static List<(string Text, bool EndsSentence)> SplitChunks(string text, bool latin)
    {
        var chunks = new List<(string, bool)>();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (!IsSentenceEnd(text, i, latin))
            {
                continue;
            }

            chunks.Add((text[start..(i + 1)], true));
            start = i + 1;
        }

        if (start < text.Length)
        {
            chunks.Add((text[start..], false));
        }

        return chunks;
    }

    private static bool IsSentenceEnd(string text, int index, bool latin)
    {
        var c = text[index];
        if (Array.IndexOf(CjkSentenceEndChars, c) >= 0)
        {
            return true;
        }

        if (!latin || Array.IndexOf(LatinSentenceEndChars, c) < 0)
        {
            return false;
        }

        if (c != '.')
        {
            return true;
        }

        // 避免在 3.14、v1.2 这类小数/版本号处断句。
        if (index > 0 && index + 1 < text.Length
            && char.IsDigit(text[index - 1]) && char.IsDigit(text[index + 1]))
        {
            return false;
        }

        var next = index + 1;
        while (next < text.Length && char.IsWhiteSpace(text[next]))
        {
            next++;
        }

        if (next < text.Length && !char.IsUpper(text[next])
            && text[next] is not '"' and not '\'' and not '(' and not '“' and not '‘')
        {
            return false;
        }

        var wordStart = index - 1;
        while (wordStart >= 0 && char.IsLetter(text[wordStart]))
        {
            wordStart--;
        }

        var word = text[(wordStart + 1)..index];
        if (word.Length == 1 && char.IsUpper(word[0]))
        {
            // U.S.、A.M. 这类缩写不是句末。
            return false;
        }

        return !LatinAbbreviations.Contains(word, StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsLatin(IReadOnlyList<RecognizedSegment> segments, string? language) =>
        SubtitleLineBreakers.Resolve(language, BuildSample(segments)) == SubtitleLineBreakMode.Latin;

    private static string StripPunctuation(string text, bool latin)
    {
        var builder = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (Array.IndexOf(AllPunctuation, c) >= 0)
            {
                // 小数、版本号中的点不属于句末标点，保留原样。
                if (latin && c == '.' && i > 0 && i + 1 < text.Length
                    && char.IsDigit(text[i - 1]) && char.IsDigit(text[i + 1]))
                {
                    builder.Append(c);
                    continue;
                }

                if (latin)
                {
                    builder.Append(' ');
                }

                continue;
            }

            builder.Append(c);
        }

        var stripped = builder.ToString();
        return latin ? CollapseSpaces(stripped) : stripped;
    }

    private static string CollapseSpaces(string text)
    {
        var builder = new StringBuilder(text.Length);
        var previousSpace = false;
        foreach (var c in text)
        {
            if (c == ' ')
            {
                if (previousSpace)
                {
                    continue;
                }

                previousSpace = true;
            }
            else
            {
                previousSpace = false;
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    private static string NormalizeForOutput(string text, bool latin)
    {
        if (!latin)
        {
            return text;
        }

        var mapped = text
            .Replace("，", ", ", StringComparison.Ordinal)
            .Replace("、", ", ", StringComparison.Ordinal)
            .Replace("。", ". ", StringComparison.Ordinal)
            .Replace("？", "? ", StringComparison.Ordinal)
            .Replace("！", "! ", StringComparison.Ordinal)
            .Replace("；", "; ", StringComparison.Ordinal)
            .Replace("：", ": ", StringComparison.Ordinal);

        var builder = new StringBuilder(mapped.Length);
        var previousSpace = false;
        foreach (var c in mapped)
        {
            var space = c == ' ';
            if (space && previousSpace)
            {
                continue;
            }

            builder.Append(c);
            previousSpace = space;
        }

        return builder.ToString().TrimEnd();
    }

    private static string BuildSample(IReadOnlyList<RecognizedSegment> segments)
    {
        var builder = new StringBuilder();
        foreach (var segment in segments)
        {
            if (builder.Length > 400)
            {
                break;
            }

            builder.Append(segment.Text);
        }

        return builder.ToString();
    }

    private string? AddPunctuation(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        lock (_gate)
        {
            if (!EnsureHandle())
            {
                return null;
            }

            var input = Marshal.StringToCoTaskMemUTF8(text);
            try
            {
                var output = Native.AddPunct(_handle, input);
                if (output == IntPtr.Zero)
                {
                    return null;
                }

                try
                {
                    return Marshal.PtrToStringUTF8(output);
                }
                finally
                {
                    Native.FreeText(output);
                }
            }
            catch (Exception)
            {

                return null;
            }
            finally
            {
                Marshal.FreeCoTaskMem(input);
            }
        }
    }

    private bool EnsureHandle()
    {
        if (_handle != IntPtr.Zero)
        {
            return true;
        }

        if (_attempted)
        {
            return false;
        }

        _attempted = true;
        var path = ResolveModelPath(_options.ModelPath);
        if (path is null)
        {
            return false;
        }

        var modelPath = Marshal.StringToCoTaskMemUTF8(path);
        var provider = Marshal.StringToCoTaskMemUTF8("cpu");
        try
        {
            var config = new OfflinePunctuationConfig
            {
                Model = new OfflinePunctuationModelConfig
                {
                    CtTransformer = modelPath,
                    NumThreads = 2,
                    Debug = 0,
                    Provider = provider
                }
            };

            _handle = Native.Create(ref config);
            return _handle != IntPtr.Zero;
        }
        catch (Exception)
        {

            return false;
        }
        finally
        {
            Marshal.FreeCoTaskMem(modelPath);
            Marshal.FreeCoTaskMem(provider);
        }
    }

    private static string? ResolveModelPath(string? path)
    {
        path = path?.Trim();
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        if (File.Exists(path))
        {
            return path;
        }

        if (!Directory.Exists(path))
        {
            return null;
        }

        foreach (var name in new[] { "model.int8.onnx", "model.onnx" })
        {
            var candidate = Path.Combine(path, name);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OfflinePunctuationModelConfig
    {
        public IntPtr CtTransformer;
        public int NumThreads;
        public int Debug;
        public IntPtr Provider;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OfflinePunctuationConfig
    {
        public OfflinePunctuationModelConfig Model;
    }

    private static class Native
    {
        [DllImport("sherpa-onnx-c-api", EntryPoint = "SherpaOnnxCreateOfflinePunctuation",
            CallingConvention = CallingConvention.Cdecl)]
        internal static extern IntPtr Create(ref OfflinePunctuationConfig config);

        [DllImport("sherpa-onnx-c-api", EntryPoint = "SherpaOnnxDestroyOfflinePunctuation",
            CallingConvention = CallingConvention.Cdecl)]
        internal static extern void Destroy(IntPtr handle);

        [DllImport("sherpa-onnx-c-api", EntryPoint = "SherpaOfflinePunctuationAddPunct",
            CallingConvention = CallingConvention.Cdecl)]
        internal static extern IntPtr AddPunct(IntPtr handle, IntPtr text);

        [DllImport("sherpa-onnx-c-api", EntryPoint = "SherpaOfflinePunctuationFreeText",
            CallingConvention = CallingConvention.Cdecl)]
        internal static extern void FreeText(IntPtr text);
    }
}