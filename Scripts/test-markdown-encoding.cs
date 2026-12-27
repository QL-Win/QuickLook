#!/usr/bin/env dotnet
#:property PublishAot=false
#:package UTF.Unknown@2.8.0
#:include ../QuickLook.Plugin/QuickLook.Plugin.MarkdownViewer/MarkdownEncoding.cs

// Run from the repository root with .NET 10: dotnet run --file Scripts/test-markdown-encoding.cs
using System.Text;
using UtfUnknown;
using QuickLook.Plugin.MarkdownViewer;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

Check([], "");
Check(Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("# Café")).ToArray(), "\uFEFF# Café");
Check(Encoding.GetEncoding(1251).GetBytes("# Привет мир"), "# Привет мир");
Check(Encoding.UTF8.GetBytes("# Café"), "# Café");
Check(Encoding.UTF8.GetBytes("# München"), "# München");

// A truncated sequence can still put UTF-8 on the shortlist.
byte[] truncated = [.. Encoding.UTF8.GetBytes("# Café"), 0xC2];
var original = CharsetDetector.DetectFromBytes(truncated).Detected.Encoding;
Check(truncated, original.GetString(truncated));

static void Check(byte[] bytes, string expected)
{
    var actual = MarkdownEncoding.Decode(bytes);
    if (actual != expected)
    {
        Console.Error.WriteLine($"Expected '{expected}', got '{actual}'");
        Environment.ExitCode = 1;
    }
}
