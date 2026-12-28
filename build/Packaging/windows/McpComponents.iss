[InstallDelete]
; Remove the previous bundled layout on upgrade.
Type: filesandordirs; Name: "{app}\mcp\assist"

#sub PackageMcp
[InstallDelete]
Type: filesandordirs; Name: "{app}\mcp\components\{#Folder}"
#if FileExists(SourceDir + "\mcp\components\" + Folder + "\" + EntryPoint)
[Components]
Name: "{#Folder}"; Description: "{#Caption}"; Types: full

[Files]
Source: "{#SourceDir}\mcp\components\{#Folder}\*"; DestDir: "{app}\mcp\components\{#Folder}"; Components: {#Folder}; Flags: ignoreversion recursesubdirs createallsubdirs
#endif
#endsub

#define Folder
#define Caption
#define EntryPoint
#define McpPackage(str Id, str Label, str FileName) Folder = Id, Caption = Label, EntryPoint = FileName, PackageMcp
#expr McpPackage("assist", "AI.Assist: C# / .NET tools", "AI.Assist.Cli.dll")
