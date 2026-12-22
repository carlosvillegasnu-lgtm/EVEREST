using System;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

[CompilerGenerated]
internal class Program
{
	private static async Task Main(string[] args)
	{
		string text = Environment.GetEnvironmentVariable("EVEREST_PORT") ?? "5199";
		HostApplicationBuilder hostApplicationBuilder = Host.CreateApplicationBuilder(args);
		hostApplicationBuilder.Logging.ClearProviders();
		hostApplicationBuilder.Logging.AddConsole((ConsoleLoggerOptions o) =>
		{
			o.LogToStandardErrorThreshold = LogLevel.Trace;
		});
		hostApplicationBuilder.Services.AddSingleton(new HttpClient
		{
			BaseAddress = new Uri("http://127.0.0.1:" + text + "/"),
			Timeout = TimeSpan.FromMinutes(10L),
			DefaultRequestHeaders = { { "X-Everest-Actor", "sherpa" } }
		});
		hostApplicationBuilder.Services.AddMcpServer((McpServerOptions o) =>
		{
			o.ServerInfo = new Implementation
			{
				Name = "everest",
				Version = "0.1.0"
			};
		}).WithStdioServerTransport().WithTools<SherpaTools>();
		await hostApplicationBuilder.Build().RunAsync();
	}
}
