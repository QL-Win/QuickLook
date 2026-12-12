# HTML viewer parser tests

Run on Windows with a .NET SDK and .NET Framework 4.6.2 or later:

```powershell
dotnet test QuickLook.Plugin.HtmlViewer.Tests/QuickLook.Plugin.HtmlViewer.Tests.csproj
```

The project compiles the production `Helper.cs` directly so the Internet Shortcut parser can be tested without starting WebView2 or opening a browser. Test files are generated in the temporary directory and removed after each check. The cases cover URLs containing query parameters, padding and equals signs in paths or fragments, plus unchanged plain URLs and the missing-entry fallback.
