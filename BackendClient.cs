using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace DocumentWorkbench;

internal sealed class BackendClient : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim gate = new(1, 1);
    private Process? process;
    private bool disposed;

    internal async Task<T> SendAsync<T>(object request, Action<string>? progress = null)
    {
        await gate.WaitAsync();
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            Process child = GetProcess();
            await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request, Json));
            await child.StandardInput.FlushAsync();
            while (true)
            {
                string? line = await child.StandardOutput.ReadLineAsync();
                if (line is null)
                    throw new InvalidOperationException("文档引擎意外退出。请重新打开文件，或检查安装目录中的 runtime 文件夹。");

                using JsonDocument message = JsonDocument.Parse(line);
                JsonElement root = message.RootElement;
                if (root.TryGetProperty("progress", out JsonElement update))
                {
                    progress?.Invoke(update.GetString() ?? "正在处理…");
                    continue;
                }
                if (!root.GetProperty("ok").GetBoolean())
                {
                    string messageText = root.GetProperty("error").GetString() ?? "文档处理失败。";
                    if (root.TryGetProperty("code", out JsonElement code) && code.GetString() == "api_key_required")
                        throw new ModelAccessException(messageText);
                    throw new InvalidOperationException(messageText);
                }
                return root.GetProperty("result").Deserialize<T>(Json)
                    ?? throw new InvalidOperationException("文档引擎未返回处理结果。");
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private Process GetProcess()
    {
        if (process is { HasExited: false })
            return process;
        process?.Dispose();

        string root = AppContext.BaseDirectory;
        string engine = Path.Combine(root, "backend", "bridge.py");
        if (!File.Exists(engine))
            throw new InvalidOperationException("安装目录缺少 backend 文件夹。请完整解压应用。");

        string portable = Path.Combine(root, "runtime", "python.exe");
        string? configured = Environment.GetEnvironmentVariable("TRANSLATION_PYTHON");
        string executable = File.Exists(portable) ? portable : configured ?? "py.exe";
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = Path.GetDirectoryName(engine)!,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (!File.Exists(portable) && configured is null)
            start.ArgumentList.Add("-3");
        foreach (string argument in new[] { "-B", "-u", engine })
            start.ArgumentList.Add(argument);

        try
        {
            var child = Process.Start(start) ?? throw new InvalidOperationException("无法启动文档引擎。");
            child.ErrorDataReceived += (_, _) => { };
            child.BeginErrorReadLine();
            process = child;
            return child;
        }
        catch (Win32Exception error)
        {
            throw new InvalidOperationException("无法启动 Python 文档引擎。请完整解压应用，或配置 TRANSLATION_PYTHON。", error);
        }
    }

    public void Dispose()
    {
        disposed = true;
        if (process is null)
            return;
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }
        finally
        {
            process.Dispose();
        }
    }
}

internal sealed class ModelAccessException(string message) : InvalidOperationException(message);

internal sealed record ModelSettings(string BaseUrl, string Model, string ApiKey, string Encoding, string Glossary);
internal sealed record EngineRow(string Kind, string Original, string Translation);
internal sealed record DocumentSnapshot(EngineRow[] Rows, bool Translated, bool Bilingual, string Target, int Pages);
internal sealed record DialogueAction(string Kind, string? File, string Target, bool? Bilingual, string Export, string Help);
internal sealed record AnswerResult(string Answer);
internal sealed record ConnectionResult(string Model);
internal sealed record ExportResult(string Output);
