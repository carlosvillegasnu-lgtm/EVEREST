using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Everest.Api;

public static class Portable
{
	private const string Resource = "everest-payload.zip";

	public static string Home { get; private set; } = AppContext.BaseDirectory;

	public static bool Active { get; private set; }

	public static void Init()
	{
		using Stream stream = typeof(Portable).Assembly.GetManifestResourceStream("everest-payload.zip");
		if (stream == null || Directory.Exists(Path.Combine(AppContext.BaseDirectory, "wwwroot")))
		{
			return;
		}
		using MemoryStream memoryStream = new MemoryStream();
		stream.CopyTo(memoryStream);
		string text = Convert.ToHexString(SHA256.HashData(memoryStream.ToArray())).Substring(0, 12).ToLowerInvariant();
		string text2 = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create);
		if (string.IsNullOrEmpty(text2))
		{
			text2 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
		}
		string text3 = Path.Combine(text2, "EVEREST");
		Directory.CreateDirectory(text3);
		string home = Path.Combine(text3, "app-" + text);
		string path = Path.Combine(home, ".desempaquetado");
		if (!File.Exists(path))
		{
			Console.WriteLine("Preparando EVEREST por primera vez…");
			string text4 = home + ".tmp";
			if (Directory.Exists(text4))
			{
				Directory.Delete(text4, recursive: true);
			}
			memoryStream.Position = 0L;
			using (ZipArchive source = new ZipArchive(memoryStream, ZipArchiveMode.Read))
			{
				source.ExtractToDirectory(text4, overwriteFiles: true);
			}
			if (Directory.Exists(home))
			{
				Directory.Delete(home, recursive: true);
			}
			Directory.Move(text4, home);
			File.WriteAllText(path, DateTime.Now.ToString("s"));
			foreach (string item in from d in Directory.GetDirectories(text3, "app-*")
				where !d.StartsWith(home, StringComparison.OrdinalIgnoreCase)
				select d)
			{
				try
				{
					Directory.Delete(item, recursive: true);
				}
				catch
				{
				}
			}
		}
		Home = home;
		Active = true;
		Environment.SetEnvironmentVariable("EVEREST_HOME", home);
		Environment.SetEnvironmentVariable("EVEREST_MOTOR", Path.Combine(home, "motor"));
	}

	public static string McpExe()
	{
		return Path.Combine(Home, OperatingSystem.IsWindows() ? "Everest.Mcp.exe" : "Everest.Mcp");
	}

	public static List<string> ConnectSherpa()
	{
		string text = McpExe();
		if (!File.Exists(text))
		{
			throw new InvalidOperationException("No encuentro el servidor de Sherpa (" + text + ")");
		}
		string folderPath = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create);
		List<string> list = new List<string> { Path.Combine(folderPath, "Claude", "claude_desktop_config.json") };
		string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
		if (Directory.Exists(path))
		{
			list.AddRange(Directory.GetDirectories(path, "Claude_*").Select((string p) =>
			{
				InlineArray5<string> buffer = default;
				buffer[0] = p;
				buffer[1] = "LocalCache";
				buffer[2] = "Roaming";
				buffer[3] = "Claude";
				buffer[4] = "claude_desktop_config.json";
				return Path.Combine(buffer);
			}));
		}
		foreach (string item in list)
		{
			Directory.CreateDirectory(Path.GetDirectoryName(item));
			JsonObject jsonObject = new JsonObject();
			if (File.Exists(item))
			{
				File.Copy(item, $"{item}.bak-{DateTime.Now:yyyyMMdd-HHmmss}", overwrite: true);
				string text2 = File.ReadAllText(item);
				if (!string.IsNullOrWhiteSpace(text2))
				{
					jsonObject = (JsonNode.Parse(text2) as JsonObject) ?? new JsonObject();
				}
			}
			JsonObject jsonObject2 = jsonObject["mcpServers"] as JsonObject;
			if (jsonObject2 == null)
			{
				jsonObject2 = (JsonObject)(jsonObject["mcpServers"] = new JsonObject());
			}
			jsonObject2["everest"] = new JsonObject { ["command"] = text };
			File.WriteAllText(item, jsonObject.ToJsonString(new JsonSerializerOptions
			{
				WriteIndented = true
			}));
		}
		return list;
	}
}
