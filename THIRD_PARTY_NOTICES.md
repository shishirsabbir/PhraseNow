# Third-party software and assets

The [MIT license](LICENSE) covers PhraseNow's original project code and artwork. The following components retain their own licenses. Their applicable notices accompany the Windows installers in the installed `Licenses` folder.

| Component | License and source |
| --- | --- |
| OpenAI Whisper model weights, including quantized English models | [MIT](native/setup/notices/Whisper.txt), [upstream project](https://github.com/openai/whisper), [pinned GGML conversions](https://huggingface.co/ggerganov/whisper.cpp/tree/98aa99a0a9db05ae2342309f5096248665f7cba3) |
| whisper.cpp and ggml b5907 | [MIT](native/setup/notices/whisper.cpp.txt), [pinned release](https://github.com/ggml-org/whisper.cpp/releases/tag/b5907) |
| Silero VAD and GGML conversion | [MIT](native/setup/notices/Silero-VAD.txt), [model source](https://huggingface.co/ggml-org/whisper-vad) |
| Libraries incorporated in the speech engine | [cpp-httplib](native/setup/notices/cpp-httplib.txt), [nlohmann/json](native/setup/notices/nlohmann-json.txt), [Abseil](native/setup/notices/Abseil-Apache-2.0.txt), [miniaudio](native/setup/notices/miniaudio.txt), [stb_vorbis](native/setup/notices/stb-vorbis.txt), [llamafile SGEMM](native/setup/notices/llamafile-sgemm.txt), [YaRN](native/setup/notices/ggml-rope-YaRN.txt) |
| Optional NVIDIA CUDA 12.4 runtime and cuBLAS | [NVIDIA license and third-party notices](native/setup/notices/CUDA.txt), [archived original agreement](native/setup/notices/CUDA.html), [official license](https://docs.nvidia.com/cuda/archive/12.4.0/eula/index.html) |
| Microsoft Visual C++ x64 Redistributable | [Installed separately from Microsoft under its license terms](https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist) |
| English benchmark audio | [Provenance and attribution](native/setup/notices/Components.txt) |
| Optional Python sounddevice module | [MIT](https://github.com/spatialaudio/python-sounddevice/blob/master/LICENSE), installed through `pip` |

## Distribution

The standard installer contains the CPU speech engine, Lightweight model, VAD model and benchmark audio. The optional model and NVIDIA engine downloads use pinned upstream assets. The offline installer also includes the other models and the listed CUDA runtime components for use with PhraseNow's app-local speech engine under the CUDA license. Setup displays the NVIDIA license before installing GPU acceleration.

Install the Microsoft Visual C++ runtime directly from Microsoft. The installers package the application, speech engines, model files, project license and component notices. The repository excludes downloaded model files, runtime binaries and generated installers.

The full component inventory, audio source attribution and original license texts are in [`native/setup/notices/`](native/setup/notices/). The OpenAI Whisper, Microsoft and NVIDIA names identify the technology and compatibility used by this independently developed project.
