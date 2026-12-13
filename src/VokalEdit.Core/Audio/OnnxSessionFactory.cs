using Microsoft.ML.OnnxRuntime;

namespace VokalEdit.Core.Audio;

public enum OnnxDevice
{
    Auto,
    Gpu,
    Cpu
}

/// <summary>
/// Creates an ONNX Runtime session with DirectML first and CPU (MLAS) fallback.
/// Auto tries the GPU, then falls back to CPU. Gpu reports a clear error instead.
/// </summary>
public static class OnnxSessionFactory
{
    public static InferenceSession Create(string modelPath, OnnxDevice device)
    {
        if (!File.Exists(modelPath))
        {
            throw new FileNotFoundException("The ONNX model file was not found.", modelPath);
        }

        var options = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL
        };

        if (device == OnnxDevice.Cpu)
        {
            options.AppendExecutionProvider_CPU();
            return new InferenceSession(modelPath, options);
        }

        try
        {
            options.AppendExecutionProvider_DML(0);
            return new InferenceSession(modelPath, options);
        }
        catch (Exception) when (device == OnnxDevice.Auto)
        {
            options.Dispose();
            var cpuOptions = new SessionOptions
            {
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL
            };
            cpuOptions.AppendExecutionProvider_CPU();
            return new InferenceSession(modelPath, cpuOptions);
        }
        catch (Exception ex)
        {
            options.Dispose();
            throw new InvalidOperationException(
                "DirectML could not start. Choose Auto or CPU in the device list. " + ex.Message, ex);
        }
    }
}
