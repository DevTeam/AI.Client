[InstallDelete]
; Remove the previous bundled layout, including on upgrade to a minimal installation.
Type: filesandordirs; Name: "{app}\mcp\assist"
Type: filesandordirs; Name: "{app}\mcp\components\assist"

#if FileExists(SourceDir + "\mcp\components\assist\AI.Assist.Cli.dll")
[Components]
Name: "assist"; Description: "AI.Assist: C# / .NET tools"; Types: full

[Files]
Source: "{#SourceDir}\mcp\components\assist\*"; DestDir: "{app}\mcp\components\assist"; Components: assist; Flags: ignoreversion recursesubdirs createallsubdirs
#endif
