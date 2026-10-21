namespace Subline.Ai.Models;

public static class ModelCatalog
{
    private const string ReleaseBase =
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/";

    private const long Mb = 1024L * 1024L;

    public static IReadOnlyList<ModelDescriptor> All { get; } = new[]
    {
        new ModelDescriptor(
            "sherpa-onnx-sense-voice-zh-en-ja-ko-yue-int8-2025-09-09",
            "SenseVoice int8",
            "P0",
            "zh · en · ja · ko · yue",
            false,
            "int8",
            158 * Mb,
            "sherpa-onnx-sense-voice-zh-en-ja-ko-yue-int8-2025-09-09.tar.bz2",
            ModelArchiveKind.TarBz2,
            ReleaseBase + "sherpa-onnx-sense-voice-zh-en-ja-ko-yue-int8-2025-09-09.tar.bz2"),

        new ModelDescriptor(
            "sherpa-onnx-streaming-zipformer-zh-int8-2025-06-30",
            "Streaming Zipformer ZH int8",
            "P0",
            "zh",
            true,
            "int8",
            126 * Mb,
            "sherpa-onnx-streaming-zipformer-zh-int8-2025-06-30.tar.bz2",
            ModelArchiveKind.TarBz2,
            ReleaseBase + "sherpa-onnx-streaming-zipformer-zh-int8-2025-06-30.tar.bz2"),

        new ModelDescriptor(
            "sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8",
            "NeMo Parakeet TDT 0.6B v2 int8",
            "P0",
            "en",
            false,
            "int8",
            460 * Mb,
            "sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8.tar.bz2",
            ModelArchiveKind.TarBz2,
            ReleaseBase + "sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8.tar.bz2"),

        new ModelDescriptor(
            "sherpa-onnx-whisper-turbo",
            "Whisper turbo",
            "P1",
            "multilingual",
            false,
            "fp32",
            538 * Mb,
            "sherpa-onnx-whisper-turbo.tar.bz2",
            ModelArchiveKind.TarBz2,
            ReleaseBase + "sherpa-onnx-whisper-turbo.tar.bz2"),

        new ModelDescriptor(
            "sherpa-onnx-paraformer-zh-int8-2025-10-07",
            "Paraformer ZH int8",
            "P1",
            "zh",
            false,
            "int8",
            218 * Mb,
            "sherpa-onnx-paraformer-zh-int8-2025-10-07.tar.bz2",
            ModelArchiveKind.TarBz2,
            ReleaseBase + "sherpa-onnx-paraformer-zh-int8-2025-10-07.tar.bz2"),

        new ModelDescriptor(
            "sherpa-onnx-nemo-canary-180m-flash-en-es-de-fr-int8",
            "NeMo Canary 180M flash int8",
            "P1",
            "en · es · de · fr",
            false,
            "int8",
            147 * Mb,
            "sherpa-onnx-nemo-canary-180m-flash-en-es-de-fr-int8.tar.bz2",
            ModelArchiveKind.TarBz2,
            ReleaseBase + "sherpa-onnx-nemo-canary-180m-flash-en-es-de-fr-int8.tar.bz2"),

        new ModelDescriptor(
            "sherpa-onnx-dolphin-base-ctc-multi-lang-int8-2025-04-02",
            "Dolphin base CTC int8",
            "P2",
            "multilingual",
            false,
            "int8",
            77 * Mb,
            "sherpa-onnx-dolphin-base-ctc-multi-lang-int8-2025-04-02.tar.bz2",
            ModelArchiveKind.TarBz2,
            ReleaseBase + "sherpa-onnx-dolphin-base-ctc-multi-lang-int8-2025-04-02.tar.bz2"),

        new ModelDescriptor(
            "sherpa-onnx-moonshine-tiny-en-quantized-2026-02-27",
            "Moonshine tiny en quantized",
            "P2",
            "en",
            false,
            "quantized",
            29 * Mb,
            "sherpa-onnx-moonshine-tiny-en-quantized-2026-02-27.tar.bz2",
            ModelArchiveKind.TarBz2,
            ReleaseBase + "sherpa-onnx-moonshine-tiny-en-quantized-2026-02-27.tar.bz2")
    };

    public static ModelDescriptor? Find(string id) =>
        All.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.Ordinal));
}