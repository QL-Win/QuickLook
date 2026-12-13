// Runs the SDK smoke scenario against a running QuickLook.
// SPDX-License-Identifier: 0BSD

using QuickLook.Sdk;
using System.Collections.Concurrent;

var first = args.Length > 0 ? args[0] : @"C:\Windows\win.ini";
var second = args.Length > 1 ? args[1] : @"C:\Windows\system.ini";

var events = new BlockingCollection<string>();
using var client = new QuickLookClient(new QuickLookClientOptions { AppName = "smoke-dotnet", AppVersion = "1.0" });
client.Connected += (_, _) => events.Add("connected");
client.Disconnected += (_, _) => events.Add("disconnected");
client.PreviewClosed += (_, e) => events.Add("preview.closed " + e.Reason.ToString().ToLowerInvariant());

try
{
    var info = await client.GetServerInfoAsync();
    Console.WriteLine($"server: ok protocol={info.Protocol} version={info.Version}");
}
catch (QuickLookException e)
{
    Console.WriteLine($"server: error {Code(e.Error)} {e.Message}");
}
PrintEvents(300);

await Report("toggle first", () => client.ToggleAsync(first));
await Task.Delay(500);

try
{
    var state = await client.GetStateAsync();
    Console.WriteLine($"state: ok visible={Bool(state.IsVisible)} owned={Bool(state.IsOwned)} path={state.Path ?? "null"}");
}
catch (QuickLookException e)
{
    Console.WriteLine($"state: error {Code(e.Error)} {e.Message}");
}

await Report("switch second", () => client.SwitchAsync(second));
await Report("open missing", () => client.OpenAsync(@"C:\definitely\missing.txt"));
await Report("toggle relative", () => client.ToggleAsync("relative.txt"));

await Report("close", () => client.CloseAsync());
PrintEvents(1000);
await Report("close again", () => client.CloseAsync());
await Report("switch while closed", () => client.SwitchAsync(first));

await Report("toggle once", async () =>
{
    await QuickLookClient.ToggleOnceAsync(first);
    return PreviewResult.Sent;
});
await Task.Delay(800);
await Report("close", () => client.CloseAsync());
PrintEvents(1000);

async Task Report(string label, Func<Task<PreviewResult>> action)
{
    try
    {
        var result = await action();
        Console.WriteLine($"{label}: ok {result.ToString().ToLowerInvariant()}");
    }
    catch (QuickLookException e)
    {
        Console.WriteLine($"{label}: error {Code(e.Error)} {e.Message}");
    }
}

void PrintEvents(int waitMs)
{
    if (events.TryTake(out var item, waitMs))
    {
        Console.WriteLine($"event: {item}");
        while (events.TryTake(out var next))
            Console.WriteLine($"event: {next}");
    }
}

static string Bool(bool value) => value ? "true" : "false";

static string Code(QuickLookError error) => error switch
{
    QuickLookError.NotRunning => "not_running",
    QuickLookError.InvalidArgument => "invalid_arg",
    QuickLookError.NotFound => "not_found",
    QuickLookError.InvalidRequest => "invalid_request",
    QuickLookError.UnknownOp => "unknown_op",
    QuickLookError.NotInstalled => "not_installed",
    _ => error.ToString().ToLowerInvariant(),
};
