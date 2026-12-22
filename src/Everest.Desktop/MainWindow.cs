using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Everest.Desktop;

internal sealed class MainWindow : Form
{
	private readonly WebView2 _web = new WebView2
	{
		Dock = DockStyle.Fill
	};

	public MainWindow(string url)
	{
		MainWindow mainWindow = this;
		Text = "EVEREST";
		Width = 1600;
		Height = 1000;
		StartPosition = FormStartPosition.CenterScreen;
		WindowState = FormWindowState.Maximized;
		Controls.Add(_web);
		Load += async (object? _, EventArgs _) =>
		{
			string userDataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EVEREST", "webview2");
			CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(null, userDataFolder, new CoreWebView2EnvironmentOptions("--enable-gpu-rasterization --ignore-gpu-blocklist"));
			await mainWindow._web.EnsureCoreWebView2Async(environment);
			mainWindow._web.CoreWebView2.Settings.IsStatusBarEnabled = false;
			mainWindow._web.CoreWebView2.Settings.AreDevToolsEnabled = true;
			mainWindow._web.CoreWebView2.DocumentTitleChanged += (object? obj, object obj2) =>
			{
				MainWindow mainWindow2 = mainWindow;
				string documentTitle = mainWindow._web.CoreWebView2.DocumentTitle;
				mainWindow2.Text = ((documentTitle != null && documentTitle.Length > 0) ? documentTitle : "EVEREST");
			};
			mainWindow._web.CoreWebView2.NewWindowRequested += (object? obj, CoreWebView2NewWindowRequestedEventArgs e) =>
			{
				if (!e.Uri.StartsWith(url) && e.Uri.StartsWith("http"))
				{
					e.Handled = true;
					Process.Start(new ProcessStartInfo(e.Uri)
					{
						UseShellExecute = true
					});
				}
			};
			mainWindow._web.Source = new Uri(url);
		};
	}
}
