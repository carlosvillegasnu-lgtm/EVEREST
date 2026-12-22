using Everest.Core;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Trace = Everest.Core.Trace;

namespace Everest.Geometry;

/// <summary>
/// The Python compute engine (motor/everest_engine): exact B-rep with OpenCascade, meshing with gmsh, FEA with scikit-fem.
/// Started on first use and kept alive; one JSON request per line, files for anything large.
/// On Windows it runs through the bundled uv.exe, which creates the Python environment the first time (a few minutes).
/// </summary>
public sealed class Engine : IDisposable
{
	public static readonly EnginePool Shared = new EnginePool();

	internal readonly object Busy = new object();

	private readonly object _gate = new object();

	private Process? _proc;

	private int _id;

	private readonly LinkedList<string> _log = new LinkedList<string>();

    public string State { get; private set; } = "parado";

    public string? LastError { get; private set; }


    /// <summary>Folder holding pyproject.toml and everest_engine/. EVEREST_MOTOR overrides; otherwise searched upwards from the app.</summary>
    public static string? MotorDir()
    {
        var env = Environment.GetEnvironmentVariable("EVEREST_MOTOR");
        if (!string.IsNullOrWhiteSpace(env) && Directory.Exists(env)) return env;
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var d = new DirectoryInfo(start);
            for (int k = 0; d is not null && k < 8; k++, d = d.Parent)
            {
                var m = Path.Combine(d.FullName, "motor");
                if (Directory.Exists(Path.Combine(m, "everest_engine"))) return m;
            }
        }
        return null;
    }


    ProcessStartInfo StartInfo()
    {
        var motor = MotorDir() ?? throw new InvalidOperationException("No encuentro la carpeta «motor» del motor de cálculo junto a EVEREST");
        var psi = new ProcessStartInfo
        {
            WorkingDirectory = motor, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        var python = Environment.GetEnvironmentVariable("EVEREST_PYTHON");
        var uv = Path.Combine(motor, OperatingSystem.IsWindows() ? "uv.exe" : "uv");
        if (!string.IsNullOrWhiteSpace(python)) psi.FileName = python;
        else if (File.Exists(uv))
        {
            psi.FileName = uv;
            foreach (var a in new[] { "run", "--project", motor, "--python", "3.12", "python" }) psi.ArgumentList.Add(a);
        }
        else psi.FileName = OperatingSystem.IsWindows() ? "python" : "python3";
        psi.ArgumentList.Add("-m");
        psi.ArgumentList.Add("everest_engine");
        return psi;
    }

	private void EnsureStarted()
	{
		Process proc = _proc;
		if (proc != null && !proc.HasExited)
		{
			return;
		}
		_proc?.Dispose();
		State = "arrancando";
		using (Trace.Lib("Python", "arrancar el motor (carga OpenCascade, gmsh, SciPy)"))
		{
			Process process = Process.Start(StartInfo()) ?? throw new InvalidOperationException("No se pudo arrancar el motor de cálculo");
			process.ErrorDataReceived += (object _, DataReceivedEventArgs e) =>
			{
				if (e.Data == null)
				{
					return;
				}
				lock (_log)
				{
					_log.AddLast(e.Data);
					while (_log.Count > 60)
					{
						_log.RemoveFirst();
					}
				}
			};
			process.BeginErrorReadLine();
			Task<string> task = process.StandardOutput.ReadLineAsync();
			if (!task.Wait(TimeSpan.FromMinutes(20L)) || task.Result == null)
			{
				try
				{
					process.Kill(entireProcessTree: true);
				}
				catch
				{
				}
				State = "error";
				throw new InvalidOperationException("El motor de cálculo no arrancó. " + Tail());
			}
			_proc = process;
			State = "listo";
		}
	}


    public string Tail()
    {
        lock (_log) return string.Join("\n", _log.Skip(Math.Max(0, _log.Count - 8)));
    }

	public JsonElement Call(string cmd, object? args = null, TimeSpan? timeout = null)
	{
		using (Trace.Lib("Puente Python", cmd))
		{
			lock (_gate)
			{
				int num = 0;
				while (true)
				{
					try
					{
						EnsureStarted();
						int num2 = ++_id;
						JsonObject jsonObject = new JsonObject
						{
							["id"] = num2,
							["cmd"] = cmd,
							["args"] = ((args == null) ? new JsonObject() : JsonSerializer.SerializeToNode(args))
						};
						_proc.StandardInput.WriteLine(jsonObject.ToJsonString());
						_proc.StandardInput.Flush();
						State = "calculando";
						Task<string> task = NextAnswer();
						CancellationToken current = EvalCancel.Current;
						try
						{
							if (!task.Wait((int)(timeout ?? TimeSpan.FromMinutes(30L)).TotalMilliseconds, current) || task.Result == null)
							{
								bool isCompleted = task.IsCompleted;
								try
								{
									_proc.Kill(entireProcessTree: true);
								}
								catch
								{
								}
								_proc = null;
								throw new InvalidOperationException(isCompleted ? ("El motor de cálculo se ha cerrado a mitad del cálculo. Lo más habitual es que falte memoria: usa un tamaño de elemento mayor o menos celdas. " + Tail()) : ("El motor de cálculo no ha respondido a tiempo. " + Tail()));
							}
						}
						catch (OperationCanceledException)
						{
							try
							{
								_proc.Kill(entireProcessTree: true);
							}
							catch
							{
							}
							_proc = null;
							State = "parado";
							throw;
						}
						State = "listo";
						using JsonDocument jsonDocument = JsonDocument.Parse(task.Result);
						JsonElement rootElement = jsonDocument.RootElement;
						ReportTrace(rootElement);
						if (!rootElement.GetProperty("ok").GetBoolean())
						{
							LastError = rootElement.GetProperty("error").GetString();
							throw new InvalidOperationException(LastError);
						}
						return rootElement.GetProperty("result").Clone();
					}
					catch (IOException) when (num == 0)
					{
						_proc = null;
					}
					num++;
				}
			}
		}
	}

	private Task<string?> NextAnswer()
	{
		Process proc = _proc;
		NodeProgress node = NodeProgress.Current;
		return Task.Run(async () =>
		{
			string text;
			while (true)
			{
				text = await proc.StandardOutput.ReadLineAsync();
				if (text == null)
				{
					return (string)null;
				}
				if (!text.Contains("\"progress\""))
				{
					break;
				}
				try
				{
					using JsonDocument jsonDocument = JsonDocument.Parse(text);
					if (!jsonDocument.RootElement.TryGetProperty("progress", out var value))
					{
						return text;
					}
					string live = ((value.TryGetProperty("live", out var value2) && value2.ValueKind == JsonValueKind.String) ? value2.GetString() : null);
					node?.Report(value.GetProperty("text").GetString() ?? "", value.GetProperty("fraction").GetDouble(), live);
				}
				catch (JsonException)
				{
					return text;
				}
			}
			return text;
		});
	}

	private static void ReportTrace(JsonElement root)
	{
		double num = 0.0;
		if (root.TryGetProperty("trace", out var value) && value.ValueKind == JsonValueKind.Array)
		{
			foreach (JsonElement item in value.EnumerateArray())
			{
				double num2 = item.GetProperty("ms").GetDouble();
				num += num2;
				Trace.Add(item.GetProperty("lib").GetString() ?? "?", item.GetProperty("op").GetString() ?? "", num2, item.GetProperty("n").GetInt32());
			}
		}
		if (root.TryGetProperty("ms", out var value2) && value2.GetDouble() - num > 0.5)
		{
			Trace.Add("NumPy (código EVEREST en Python)", "cálculo propio del motor", value2.GetDouble() - num, 1);
		}
	}


    public void Dispose()
    {
        try { _proc?.StandardInput.Close(); _proc?.WaitForExit(2000); _proc?.Kill(true); } catch { }
        _proc?.Dispose();
    }
}

