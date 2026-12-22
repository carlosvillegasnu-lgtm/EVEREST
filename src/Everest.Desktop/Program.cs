using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Everest.Api;
using Microsoft.Web.WebView2.Core;

namespace Everest.Desktop;

internal static class Program
{
	private const int Port = 5199;

	[STAThread]
	private static void Main(string[] args)
	{
		ApplicationConfiguration.Initialize();
		string text = $"http://127.0.0.1:{5199}";
		bool flag = Answers(text);
		Exception failed = null;
		if (!flag)
		{
			MethodInfo entry = typeof(Portable).Assembly.EntryPoint;
			string[] serverArgs = args.Where((string a) => a != "--no-browser").Concat(["--no-browser"]).ToArray();
			if (!serverArgs.Contains("--port"))
			{
				string[] array = serverArgs;
				int num = 0;
				string[] array2 = new string[2 + array.Length];
				ReadOnlySpan<string> readOnlySpan = new ReadOnlySpan<string>(array);
				readOnlySpan.CopyTo(new Span<string>(array2).Slice(num, readOnlySpan.Length));
				num += readOnlySpan.Length;
				array2[num] = "--port";
				num++;
				array2[num] = 5199.ToString();
				serverArgs = array2;
			}
			Thread thread = new Thread(() =>
			{
				try
				{
					entry.Invoke(null, new object[1] { serverArgs });
				}
				catch (Exception ex)
				{
					failed = ex.InnerException ?? ex;
				}
			});
			thread.IsBackground = true;
			thread.Name = "EVEREST servidor";
			thread.Start();
		}
		using Form form = new Form
		{
			Text = "EVEREST",
			Width = 360,
			Height = 120,
			StartPosition = FormStartPosition.CenterScreen,
			FormBorderStyle = FormBorderStyle.FixedDialog,
			MaximizeBox = false
		};
		form.Controls.Add(new Label
		{
			Text = "Arrancando EVEREST…",
			Dock = DockStyle.Fill,
			TextAlign = ContentAlignment.MiddleCenter,
			Font = new Font("Segoe UI", 11f)
		});
		form.Show();
		Application.DoEvents();
		Stopwatch stopwatch = Stopwatch.StartNew();
		while (!Answers(text) && failed == null && stopwatch.Elapsed < TimeSpan.FromMinutes(3L))
		{
			Application.DoEvents();
			Thread.Sleep(150);
		}
		form.Close();
		if (failed != null || !Answers(text))
		{
			MessageBox.Show("EVEREST no ha podido arrancar.\n\n" + failed?.Message, "EVEREST", MessageBoxButtons.OK, MessageBoxIcon.Hand);
			return;
		}
		string text2 = null;
		try
		{
			text2 = CoreWebView2Environment.GetAvailableBrowserVersionString();
		}
		catch
		{
		}
		if (text2 == null)
		{
			Process.Start(new ProcessStartInfo(text)
			{
				UseShellExecute = true
			});
			using Form form2 = new Form
			{
				Text = "EVEREST",
				Width = 420,
				Height = 150,
				StartPosition = FormStartPosition.CenterScreen
			};
			form2.Controls.Add(new Label
			{
				Text = "EVEREST está abierto en tu navegador (este equipo no tiene WebView2 para la ventana propia).\nCierra esta ventana para salir.",
				Dock = DockStyle.Fill,
				TextAlign = ContentAlignment.MiddleCenter
			});
			Application.Run(form2);
		}
		else
		{
			Application.Run(new MainWindow(text));
		}
		Environment.Exit(0);
	}

	private static bool Answers(string url)
	{
		try
		{
			using HttpClient httpClient = new HttpClient
			{
				Timeout = TimeSpan.FromSeconds(1L)
			};
			return httpClient.GetAsync(url + "/api/engine").Result.IsSuccessStatusCode;
		}
		catch
		{
			return false;
		}
	}
}
