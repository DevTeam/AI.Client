param([string]$Executable = "$PSScriptRoot/../src/AI.Host/bin/Debug/net11.0/AI.Host.exe")
$ErrorActionPreference = "Stop"
$root = Join-Path ([IO.Path]::GetTempPath()) ("browser-smoke-" + [guid]::NewGuid())
$null = New-Item -ItemType Directory -Path $root
$old = $env:AI_BROWSER_FIXTURE
$env:AI_BROWSER_FIXTURE = "1"
$server = Start-Process -FilePath $Executable -ArgumentList "--data-dir `"$root`" --urls http://127.0.0.1:0 --serve-web" -PassThru -WindowStyle Hidden -RedirectStandardOutput "$root/output.log" -RedirectStandardError "$root/error.log"
try {
    for ($i=0; $i -lt 100; $i++) {
        Start-Sleep -Milliseconds 200
        if ($server.HasExited) { throw "Startup failed. See $root" }
        if ((Get-Content "$root/output.log" -Raw) -match 'Now listening on: (http://127.0.0.1:\d+)') { $url=$Matches[1]; break }
    }
    if (!$url) { throw "Missing Host address in $root" }
    function Invoke-FixturePost($path, $body) {
        Invoke-RestMethod -Uri "$url/api/$path" -Method Post -ContentType application/json -Body ($body | ConvertTo-Json -Compress) -TimeoutSec 25
    }
    $project = (Invoke-FixturePost projects @{name="Test";description="Fixture"}).id
    $details = Invoke-FixturePost "projects/$project/chats" @{title="Fixture"}
    $chat = $details.id
    $messages = "projects/$project/chats/$chat/messages"
    $rootId = [guid]::NewGuid()
    $details = Invoke-FixturePost $messages @{id=$rootId;role="user";content="Start";revision=$details.revision;branchId=$chat}
    $path = "projects/$project/chats/$chat/browser/$chat"
    foreach ($action in "open","inspect","frame","diagnostics","evidence","history","close") {
        if ($action -eq "history") {
            $lease = (Invoke-FixturePost $path @{action="take"}).lease
            if (!$lease) { throw "Lease missing" }
            foreach ($blocked in "frame","take","click","evidence") {
                if (!(Invoke-FixturePost $path @{action=$blocked}).error) { throw "Unleased $blocked accepted" }
            }
            $button = ($inspection | ConvertFrom-Json)[0]
            $click = Invoke-FixturePost $path @{action="click";lease=$lease;x=$button[2];y=$button[3]}
            if ($click.error -or (Invoke-FixturePost $path @{action="read";lease=$lease}).data -notmatch "Trusted") { throw "Click failed" }
            $original = $click.activeTab
            $second = Invoke-FixturePost $path @{action="newTab";lease=$lease}
            if ($second.tabs.Count -ne 2 -or (Invoke-FixturePost $path @{action="read";lease=$lease}).data -match "Trusted") { throw "New tab failed" }
            if (!(Invoke-FixturePost $path @{action="click";lease=$lease;targetTab=$original;x=0.01;y=0.01}).error) { throw "Stale tab click accepted" }
            $selected = Invoke-FixturePost $path @{action="selectTab";lease=$lease;text=$original}
            if ($selected.activeTab -ne $original -or (Invoke-FixturePost $path @{action="read";lease=$lease}).data -notmatch "Trusted") { throw "Tab state lost" }
            if ((Invoke-FixturePost $path @{action="closeTab";lease=$lease}).activeTab -ne $second.activeTab) { throw "Close tab failed" }
            Write-Output "Tabs OK"
            foreach ($size in "phone","tablet","desktop") {
                $dimensions = Invoke-FixturePost $path @{action="viewport";lease=$lease;text=$size}
                if ($dimensions.error -or !$dimensions.data) { throw "Resize failed" }
                Write-Output "$size $($dimensions.data)"
            }
            $field = ((Invoke-FixturePost $path @{action="inspect";lease=$lease}).data | ConvertFrom-Json)[1]
            $null = Invoke-FixturePost $path @{action="click";lease=$lease;x=$field[2];y=$field[3]}
            $null = Invoke-FixturePost $path @{action="text";lease=$lease;text="test"}
            if ((Invoke-FixturePost $path @{action="key";lease=$lease;text="Backspace"}).error) { throw "Keyboard failed" }
            if ((Invoke-FixturePost $path @{action="resume";lease=$lease}).error) { throw "Resume failed" }
            if (!(Invoke-FixturePost $path @{action="click";lease=$lease}).error) { throw "Stale lease accepted" }
            Write-Output "Control OK"
            $null = Invoke-FixturePost $path @{action="close"}
            $restored = Invoke-FixturePost $path @{action="open"}
            if ($restored.activeTab -ne $second.activeTab -or $restored.viewports.($second.activeTab) -ne "desktop") { throw "Restore failed" }
            Write-Output "Restore OK"
            $details = Invoke-FixturePost $messages @{parentId=$rootId;role="assistant";content="Parent";revision=$details.revision;branchId=$chat}
            $child = [guid]::NewGuid()
            $details = Invoke-FixturePost $messages @{id=$child;parentId=$rootId;role="assistant";content="Child";revision=$details.revision;branchId=$child;parentBranchId=$chat}
            $lease = (Invoke-FixturePost $path @{action="take"}).lease
            $null = Invoke-FixturePost $path @{action="viewport";lease=$lease;text="phone"}
            $null = Invoke-FixturePost $path @{action="resume";lease=$lease}
            $childPath = "projects/$project/chats/$chat/browser/$child"
            $fork = Invoke-FixturePost $childPath @{action="open"}
            if ($fork.error -or $fork.activeTab -eq $restored.activeTab -or $fork.viewports.($fork.activeTab) -ne "desktop") { throw "Fork checkpoint failed $($fork.error)" }
            $deleted = Invoke-RestMethod -Method Delete -Uri "$url/api/projects/$project/chats/$chat/branches/${child}?revision=$($details.revision)"
            if (!$deleted.isDeleted -or !(Invoke-FixturePost $childPath @{action="open"}).error) { throw "Deleted branch accepted" }
            if ((Get-ChildItem "$root/users/*/browser/*" -Directory | Measure-Object).Count -ne 1) { throw "Child profile left behind" }
            Write-Output "Cleanup OK"
            Write-Output "Fork OK"
        }
        $result = Invoke-FixturePost $path @{action=$action}
        if ($action -eq "inspect") { $inspection = $result.data }
        if ($result.error) { throw $result.error }
        if ($action -eq "frame" -and !$result.data.StartsWith("/9j/")) { throw "Expected JPEG" }
        Write-Output "$action OK $($result.data.Length)"
    }
}
finally {
    $env:AI_BROWSER_FIXTURE = $old
    if (!$server.HasExited) { $server.Kill($true); $server.WaitForExit() }
    Write-Output "Logs and test data in $root"
}
