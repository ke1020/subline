下面按“桌面 CPU 常驻、可热切换、兼顾中英/多语种、流式/非流式”的工程视角排序。**不是严格 WER 排行榜**，因为只看资产名和大小无法得出真实错误率；最终要用你的测试集（CER/WER、RTF、首字延迟、峰值内存）复测。模型大小是压缩包大小，不等于运行内存。

## 一、典型模型优先级排序

| 优先级 | 典型资产 | 模式/语言 | 大小 | 综合判断 |
|---|---|---|---|---|
| **P0 默认离线多语** | `sherpa-onnx-sense-voice-zh-en-ja-ko-yue-int8-2025-09-09.tar.bz2` | 非流式，中英日韩粤 | 158 MB | **桌面默认首选**：准确率、速度、体积平衡最好；非自回归速度快；适合中英混合。稳定回退可用 `...int8-2024-07-17` 155 MB；要极限精度再用非 int8 845 MB |
| **P0 中文实时** | `sherpa-onnx-streaming-zipformer-zh-int8-2025-06-30.tar.bz2` | 流式，中文 | 126 MB | **中文实时默认**：低延迟、CPU 友好、体积小。高精度可切 `...zh-xlarge-int8-2025-06-30` 570 MB，但更慢更占内存 |
| **P0 英文离线** | `sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8.tar.bz2` / `...v3-int8` | 非流式，英文/待验证多语 | 460/465 MB | 英文准确率和速度都很强，适合桌面离线高精度英文。v2 英文稳妥；v3 先在你的语料验证后再设默认 |
| **P1 多语种离线通用** | `sherpa-onnx-whisper-turbo.tar.bz2` | 非流式，多语种 | 538 MB | 多语种覆盖和鲁棒性好，turbo 比 large 更适合桌面；实时性一般。高精度可切 `sherpa-onnx-whisper-large-v3.tar.bz2` 1020 MB，但更慢 |
| **P1 中文非流式后备** | `sherpa-onnx-paraformer-zh-int8-2025-10-07.tar.bz2` | 非流式，中文 | 218 MB | 中文稳定、非自回归快，适合作为 SenseVoice 的对照/后备；纯中文场景很成熟 |
| **P1 轻量多语离线** | `sherpa-onnx-nemo-canary-180m-flash-en-es-de-fr-int8.tar.bz2` | 非流式，英西德法 | 147 MB | 体积小、速度快，四语种轻量选择；准确率中等偏上，适合资源受限 |
| **P1 英文低延迟流式** | `sherpa-onnx-nemotron-speech-streaming-en-0.6b-80ms-int8-2026-04-25.tar.bz2` 等 | 流式，英文 | 442 MB 左右 | 按延迟选 80/160/560/1120 ms；80/160 ms 低延迟，560/1120 ms 更准。适合英文实时字幕 |
| **P1 英文流式备选** | `sherpa-onnx-nemo-parakeet-unified-en-0.6b-int8-streaming-240ms.tar.bz2` 等 | 流式，英文 | 478 MB | 统一模型流式版本，适合和 Nemotron 对比选型 |
| **P2 超轻量短语音** | `sherpa-onnx-moonshine-tiny-en-quantized-2026-02-27.tar.bz2` / `base` | 非流式/短语音，英文等 | 28.5/106 MB | 极轻、启动快，适合命令词、短语音、低配机；准确率明显低于 P0/P1 |
| **P2 多语种轻量实验** | `sherpa-onnx-dolphin-base-ctc-multi-lang-int8-2025-04-02.tar.bz2` | 非流式，多语 | 76.9 MB | 体积很小，多语种实验价值大；准确率需实测，不建议直接做默认 |
| **P2 超多语种覆盖** | `sherpa-onnx-omnilingual-asr-1600-languages-300M-ctc-v2-int8-2026-02-05.tar.bz2` | 非流式，1600 语言 | 279 MB | 覆盖极广，适合 fallback；单语准确率通常不如专用模型。1B 版更准但 750 MB+，更慢 |
| **P2 高配高精度中英** | `sherpa-onnx-fire-red-asr-large-zh_en-fp16-2025-02-16.tar.bz2` | 非流式，中英 | 1.93 GB | 高精度离线，重；适合高配桌面/GPU，按需加载，不适合默认常驻 |
| **P3 新模型/实验** | `sherpa-onnx-sense-voice-funasr-nano-int8-2025-12-17` 179 MB；`sherpa-onnx-qwen3-asr-0.6B-int8-2026-03-25` 838 MB；`sherpa-onnx-cohere-transcribe-14-lang-int8-2026-04-01` 1.58 GB | 非流式/多语 | 见左 | 新、能力强但成熟度和桌面速度需实测；Cohere/Qwen3 偏重，适合按需 |
| **P3 旧模型/专用平台** | 2023 旧 Zipformer、LSTM、Conformer、Wenet、TeleSpeech、`*-rknn`、`*-ascend*`、`*-qnn-*` | 多种 | — | 除兼容性需求外不做默认；RKNN/Ascend/QNN 是平台专用，x64 桌面一般不用 |

## 二、推荐默认组合

1. **VAD 必配**：`silero_vad_v5.onnx` 2.21 MB，或更轻的 `ten-vad.int8.onnx` 126 KB。所有长音频/实时流先过 VAD 和端点检测。
2. **中文/中英混合离线默认**：SenseVoice int8 2025-09-09；后备 Paraformer zh int8 2025-10-07；高配高精度再挂 FireRedASR。
3. **中文实时默认**：Streaming Zipformer ZH int8 2025-06-30；高精度切 xlarge int8。
4. **英文离线默认**：Parakeet TDT 0.6B v2/v3 int8；多语种回退 Whisper turbo。
5. **英文实时默认**：Nemotron 80/160 ms 低延迟；需要更准时切 560/1120 ms。
6. **多语种离线默认**：Whisper turbo；要覆盖 1600 语言用 Omnilingual 300M int8 做 fallback；轻量四语用 Canary 180m int8。
7. **超低配/短语音**：Moonshine tiny/base quantized。

## 三、桌面多模型工程建议

- 做 **manifest 清单**：模型 ID、路径、sha256、语言、流式/非流式、int8/fp16/fp32、大小、推荐延迟、标签。
- **只常驻 1 个默认 ASR + 1 个 VAD**；大模型按需异步加载，LRU 缓存，避免同时加载 Whisper large/Cohere/FireRed。
- CPU 优先 **int8**；GPU 或高配再用 fp16/非 int8。
- 自建评测集：中文、英文、中英混合、噪声、口音各 30–100 条，记录 **CER/WER、RTF、首字延迟、峰值内存、冷启动**。
- 标点/ITN 要单独考虑：列表里只有 `itn_zh_number.fst` 这类数字 ITN，标点模型需另配或依赖模型输出。
- 结论：**默认组合选 SenseVoice int8 + Streaming Zipformer ZH int8 + Parakeet int8 + Whisper turbo + silero_vad_v5**，覆盖大多数桌面场景；其他模型作为按需下载/实验项。