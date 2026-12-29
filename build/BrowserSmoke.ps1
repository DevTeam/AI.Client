param([string]$Executable = "$PSScriptRoot/../src/AI.Host/bin/Debug/net11.0/AI.Host.exe", [string]$AttachDesktop, [switch]$Internet, [switch]$LongTurn, [switch]$AutoPort)
$ErrorActionPreference = "Stop"
$root = Join-Path ([IO.Path]::GetTempPath()) ("browser-smoke-" + [guid]::NewGuid())
$null = New-Item -ItemType Directory -Path $root
$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$listener.Start()
$trap = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$trap.Start()
$trapPort = $trap.LocalEndpoint.Port
$oldPort = $env:AI_BROWSER_TEST_PORT
$env:AI_BROWSER_TEST_PORT = $listener.LocalEndpoint.Port
$site = "http://127.0.0.1:$env:AI_BROWSER_TEST_PORT"
if ($AutoPort) { $env:AI_BROWSER_TEST_PORT = $null }
$fixtureScript = {
    param($listener,$trapPort)
    while ($listener.Server.IsBound) {
        if (!$listener.Pending()) { Start-Sleep -Milliseconds 20; continue }
        $client = $listener.AcceptTcpClient()
        try {
            $stream = $client.GetStream()
            $stream.ReadTimeout = 1500
            $reader = [IO.StreamReader]::new($stream)
            $request = $reader.ReadLine()
            while ($reader.ReadLine()) {}
            $page = "<body>Loopback fixture<script>document.body.append(localStorage.seen?' returning':' fresh');document.body.append(document.cookie.includes('test=1')?' cookie':' empty');document.cookie='test=1; Max-Age=3600; SameSite=Strict';localStorage.seen='1';fetch('http://127.0.0.1:$trapPort/blocked',{mode:'no-cors'}).catch(()=>document.body.append(' blocked'))</script></body>"
            $status = if ($request -like "GET /redirect *") { "302 Found`r`nLocation: http://127.0.0.1:$trapPort/redirect" } else { "200 OK" }
            $data = [Text.Encoding]::ASCII.GetBytes("HTTP/1.1 $status`r`nContent-Type: text/html`r`nContent-Length: $($page.Length)`r`nConnection: close`r`n`r`n$page")
            $stream.Write($data)
        } catch [IO.IOException] { } finally { $client.Dispose() }
    }
}
$fixtureJob = $null
$oldWeb = $env:AI_BROWSER_PUBLIC_WEB
$env:AI_BROWSER_PUBLIC_WEB = if ($Internet) { $null } else { "0" }
$old = $env:AI_BROWSER_ENABLED
$env:AI_BROWSER_ENABLED = $null
$launch = "--data-dir `"$root`""
if ([IO.Path]::GetFileNameWithoutExtension($Executable) -ne "AI.Desktop") { $launch += " --urls http://127.0.0.1:0 --serve-web" }
if ($AttachDesktop) { $launch += " --public-web --no-tray" }
$server = Start-Process -Environment @{ DOTNET_ENVIRONMENT = "BrowserSmoke" } -FilePath $Executable -ArgumentList $launch -PassThru -WindowStyle Hidden -RedirectStandardOutput "$root/output.log" -RedirectStandardError "$root/error.log"
try {
    for ($i=0; $i -lt 100; $i++) {
        Start-Sleep -Milliseconds 200
        if ($server.HasExited) { throw "Startup failed. See $root" }
        if (Test-Path "$root/host.json") {
            $publication = Get-Content "$root/host.json" -Raw | ConvertFrom-Json
            if ($publication.processId -ne $server.Id) { throw "Test server ownership mismatch" }
            $url = $publication.address.TrimEnd("/")
            break
        }
    }
    if (!$url) { throw "Missing Host address in $root" }
    if ($AttachDesktop) {
        $previousDirectory = $env:AI_CLIENT_DATA_DIRECTORY
        $previousAddress = $env:AI_CLIENT_HOST_ADDRESS
        try {
            $env:AI_CLIENT_DATA_DIRECTORY = $root
            $env:AI_CLIENT_HOST_ADDRESS = $url
            $desktop = Start-Process -FilePath $AttachDesktop -ArgumentList "--data-dir `"$root`"" -WindowStyle Hidden -PassThru -RedirectStandardOutput "$root/desktop.log"
        }
        finally {
            $env:AI_CLIENT_DATA_DIRECTORY = $previousDirectory
            $env:AI_CLIENT_HOST_ADDRESS = $previousAddress
        }
        for ($i=0; $i -lt 100; $i++) {
            Start-Sleep -Milliseconds 200
            $timeline = Get-Content "$root/desktop.log" -Raw
            if ($timeline -match 'mode=shared') { break }
            if ($timeline -match 'mode=failed') { throw "Desktop startup failed. See $root" }
        }
        if ($i -eq 100) { throw "Desktop did not attach. See $root" }
        Write-Output "Shared Host OK"
    }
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
    function Invoke-FixtureAgent($body) {
        Invoke-RestMethod -Uri "$url/api/$path" -Method Post -ContentType application/json -Headers @{"X-Browser-Fixture"="agent"} -Body ($body | ConvertTo-Json -Compress) -TimeoutSec 25
    }
    $idle = Invoke-FixturePost $path @{action="status"}
    if ($idle.capabilities -or $idle.agentSession) { throw "Watching started a worker" }
    foreach ($action in "open","inspect","frame","diagnostics","evidence","history","close") {
        if ($action -eq "history") {
            $lease = (Invoke-FixturePost $path @{action="take"}).lease
            if (!$lease) { throw "Lease missing" }
            foreach ($blocked in "frame","take","click","evidence") {
                if (!(Invoke-FixturePost $path @{action=$blocked}).error) { throw "Unleased $blocked accepted" }
            }
            $button = ($inspection | ConvertFrom-Json)[0]
            $click = Invoke-FixturePost $path @{action="click";lease=$lease;x=$button.x;y=$button.y}
            if ($click.error -or (Invoke-FixturePost $path @{action="read";lease=$lease}).data -notmatch "Trusted") { throw "Click failed" }
            $original = $click.activeTab
            $second = Invoke-FixturePost $path @{action="newTab";lease=$lease}
            if ($second.tabs.Count -ne 2 -or (Invoke-FixturePost $path @{action="read";lease=$lease}).data -match "Trusted") { throw "New tab failed" }
            if (!(Invoke-FixturePost $path @{action="click";lease=$lease;targetTab=$original;x=0.01;y=0.01}).error) { throw "Stale tab click accepted" }
            $selected = Invoke-FixturePost $path @{action="selectTab";lease=$lease;text=$original}
            if ($selected.activeTab -ne $original -or (Invoke-FixturePost $path @{action="read";lease=$lease}).data -notmatch "Trusted") { throw "Tab state lost" }
            if ((Invoke-FixturePost $path @{action="closeTab";lease=$lease}).activeTab -ne $second.activeTab) { throw "Close tab failed" }
            Write-Output "Tabs OK"
            foreach ($blocked in $url,"file:///","http://127.0.0.1:$trapPort/") {
                if (!(Invoke-FixturePost $path @{action="navigate";lease=$lease;text=$blocked}).error) { throw "Privileged URL accepted" }
            }
            $navigation = Invoke-FixturePost $path @{action="navigate";lease=$lease;text=$site}
            if ($navigation.error) { throw $navigation.error }
            Start-Sleep -Milliseconds 500
            $page = Invoke-FixturePost $path @{action="read";lease=$lease}
            $chunk = Invoke-FixturePost $path @{action="read";lease=$lease;startIndex=1;maxLength=5}
            if ($chunk.nextIndex -ne 6 -or $chunk.data -ne $page.data.Substring(1,5)) { throw "Read pagination failed" }
            if ($trap.Pending() -or $page.data -notmatch "fresh empty blocked") { throw "Network isolation failed $($page.data)" }
            if (!(Invoke-FixturePost $path @{action="navigate";lease=$lease;text="$site/redirect"}).error -or $trap.Pending()) { throw "Redirect escaped" }
            $again = Invoke-FixturePost $path @{action="navigate";lease=$lease;text="$site/private?token=synthetic#discard"}
            if ($again.error -or $again.origins.($again.activeTab) -ne $site) { throw "Origin projection failed" }
            $still = Invoke-FixturePost $path @{action="frame";lease=$lease}
            for ($retry = 0; $retry -lt 8; $retry++) {
                $next = Invoke-FixturePost $path @{action="frame";lease=$lease;previousFrame=$still.frameId}
                if ($next.frameId -and !$next.data -and $next.frameId -eq $still.frameId) { break }
                $still = $next
            }
            if ($retry -eq 8) { throw "Unchanged frame was retransmitted" }
            $null = Invoke-FixturePost $path @{action="resume";lease=$lease}
            $external = Invoke-FixturePost $path @{action="evidence"}
            if (!$external.data) { throw "External snapshot failed $($external.error)" }
            $lease = (Invoke-FixturePost $path @{action="take"}).lease
            if ($Internet) {
                $visit = Invoke-FixturePost $path @{action="navigate";lease=$lease;text="https://example.com/"}
                $body = Invoke-FixturePost $path @{action="read";lease=$lease}
                if ($visit.error -or $body.data -notmatch 'documentation examples|Example Domain') { throw "Public HTTPS failed $($visit.error) $($body.data.Substring(0,[Math]::Min(140,$body.data.Length)))" }
                $null = Invoke-FixturePost $path @{action="resume";lease=$lease}
                if (!(Invoke-FixturePost $path @{action="evidence"}).data) { throw "Public snapshot failed" }
                $lease = (Invoke-FixturePost $path @{action="take"}).lease
                $null = Invoke-FixturePost $path @{action="navigate";lease=$lease;text=$site}
                Write-Output "Public HTTPS and screenshot OK"
            }
            Write-Output "Network and external snapshot OK"
            $null = Invoke-FixturePost $path @{action="newTab";lease=$lease}
            $second = Invoke-FixturePost $path @{action="tabs";lease=$lease}
            foreach ($size in "phone","tablet","844x390","desktop") {
                $dimensions = Invoke-FixturePost $path @{action="viewport";lease=$lease;text=$size}
                if ($dimensions.error -or !$dimensions.data) { throw "Resize failed" }
                Write-Output "$size $($dimensions.data)"
            }
            $field = ((Invoke-FixturePost $path @{action="inspect";lease=$lease}).data | ConvertFrom-Json)[1]
            $null = Invoke-FixturePost $path @{action="click";lease=$lease;x=$field.x;y=$field.y}
            $null = Invoke-FixturePost $path @{action="text";lease=$lease;text="test"}
            if ((Invoke-FixturePost $path @{action="key";lease=$lease;text="Backspace"}).error) { throw "Keyboard failed" }
            if ((Invoke-FixturePost $path @{action="resume";lease=$lease}).error) { throw "Resume failed" }
            if (!(Invoke-FixturePost $path @{action="click";lease=$lease}).error) { throw "Stale lease accepted" }
            $control = Invoke-FixturePost $path @{action="take"}
            $nodes = (Invoke-FixturePost $path @{action="inspect";lease=$control.lease}).data | ConvertFrom-Json
            $range = $nodes | Where-Object name -eq "Drag test"
            $drag = Invoke-FixturePost $path @{action="drag";lease=$control.lease;x=($range.x-0.045);y=$range.y;endX=($range.x+0.04);endY=$range.y}
            if ($drag.error -or (Invoke-FixturePost $path @{action="read";lease=$control.lease}).data -notmatch 'Dragged') { throw "Drag failed $($drag.error) $($range.x),$($range.y)" }
            $nodes = (Invoke-FixturePost $path @{action="inspect";lease=$control.lease}).data | ConvertFrom-Json
            $replace = ($nodes | Where-Object name -eq "Replace").ref
            if (!$replace) { throw "Missing element reference" }
            $act = @{action="click";lease=$control.lease;reference=$replace}
            if ((Invoke-FixturePost $path $act).error -or !(Invoke-FixturePost $path $act).error) { throw "Stale reference accepted" }
            $null = Invoke-FixturePost $path @{action="resume";lease=$control.lease}
            Write-Output "Control OK"
            $null = Invoke-FixturePost $path @{action="close"}
            $restored = Invoke-FixturePost $path @{action="open"}
            if ($restored.activeTab -ne $second.activeTab -or $restored.viewports.($second.activeTab) -ne "desktop") { throw "Restore failed" }
            $lease = (Invoke-FixturePost $path @{action="take"}).lease
            $null = Invoke-FixturePost $path @{action="selectTab";lease=$lease;text=$again.activeTab}
            $same = Invoke-FixturePost $path @{action="read";lease=$lease}
            if ($same.data -notmatch "returning cookie") { throw "Profile lost $($same.data)" }
            $null = Invoke-FixturePost $path @{action="selectTab";lease=$lease;text=$restored.activeTab}
            $null = Invoke-FixturePost $path @{action="resume";lease=$lease}
            Write-Output "Restore OK"
            $lease = (Invoke-FixturePost $path @{action="take"}).lease
            $null = Invoke-FixturePost $path @{action="detach";lease=$lease}
            $paused = Invoke-FixturePost $path @{action="open"}
            if (!$paused.paused -or !(Invoke-FixturePost $path @{action="frame"}).error) { throw "Detached controller exposed frames" }
            $newLease = (Invoke-FixturePost $path @{action="take"}).lease
            if (!$newLease -or $lease -eq $newLease) { throw "Control generation was reused" }
            $null = Invoke-FixturePost $path @{action="resume";lease=$newLease}
            Write-Output "Disconnect OK"
            $details = Invoke-FixturePost $messages @{parentId=$rootId;role="assistant";content="Parent";revision=$details.revision;branchId=$chat}
            $child = [guid]::NewGuid()
            $details = Invoke-FixturePost $messages @{id=$child;parentId=$rootId;role="assistant";content="Child";revision=$details.revision;branchId=$child;parentBranchId=$chat}
            $lease = (Invoke-FixturePost $path @{action="take"}).lease
            $null = Invoke-FixturePost $path @{action="viewport";lease=$lease;text="phone"}
            $null = Invoke-FixturePost $path @{action="resume";lease=$lease}
            $childPath = "projects/$project/chats/$chat/browser/$child"
            $fork = Invoke-FixturePost $childPath @{action="open"}
            if ($fork.error -or $fork.activeTab -eq $restored.activeTab -or $fork.viewports.($fork.activeTab) -ne "desktop") { throw "Fork checkpoint failed $($fork.error)" }
            $childLease = (Invoke-FixturePost $childPath @{action="take"}).lease
            $null = Invoke-FixturePost $childPath @{action="selectTab";lease=$childLease;text=($fork.origins.PSObject.Properties | Where-Object Value -eq $site).Name}
            $fresh = Invoke-FixturePost $childPath @{action="read";lease=$childLease}
            if ($fresh.data -notmatch "fresh empty") { throw "Fork profile isolation failed $($fresh.data)" }
            if (Get-ChildItem "$root/users/*/browser/*/*.json" | Select-String -SimpleMatch 'synthetic') { throw "Query persisted" }
            Write-Output "Profile isolation OK"
            $deleted = Invoke-RestMethod -Method Delete -Uri "$url/api/projects/$project/chats/$chat/branches/${child}?revision=$($details.revision)"
            if (!$deleted.isDeleted -or !(Invoke-FixturePost $childPath @{action="open"}).error) { throw "Deleted branch accepted" }
            if ((Get-ChildItem "$root/users/*/browser/*" -Directory | Measure-Object).Count -ne 1) { throw "Child profile left behind" }
            Write-Output "Cleanup OK"
            Write-Output "Fork OK"
        }
        $result = Invoke-FixturePost $path @{action=$action}
        if ($action -eq "open") {
            $origin = $result.capabilities.developmentOrigin
            if ($origin -notmatch '^http://127[.]0[.]0[.]1:[0-9]+$') { throw "Missing development origin" }
            if ($AutoPort) {
                $listener.Stop()
                $site = $origin
                $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, ([uri]$site).Port)
                $listener.Start()
            } elseif ($origin -ne $site) { throw "Wrong configured port" }
            $fixtureJob = Start-ThreadJob -ArgumentList $listener,$trapPort -ScriptBlock $fixtureScript
        }
        if ($action -eq "evidence") {
            $ids = (Invoke-FixturePost $path @{action="snapshots"}).data | ConvertFrom-Json
            if ($ids -notcontains $result.data) { throw "Missing evidence" }
            $loaded = Invoke-FixturePost $path @{action="snapshot";text=$result.data}
            if (!$loaded.data.StartsWith("/9j/")) { throw "Invalid evidence" }
        }
        if ($action -eq "frame") {
            $live = Invoke-FixturePost $path @{action="status"}
            if (!$live.capabilities -or $live.agentSession) { throw "Unexpected browser session status" }
            if (($result.activity.action -join ",") -ne "open,inspect") { throw "Missing activity" }
            $next = Invoke-FixturePost $path @{action="frame";afterSequence=$result.sequence}
            if ($next.activity) { throw "Repeated activity" }
            if ($LongTurn) {
                # Only frame requests for longer than the two-minute worker idle timeout.
                $elapsed = [Diagnostics.Stopwatch]::StartNew()
                while ($elapsed.Elapsed.TotalSeconds -lt 125) {
                    Start-Sleep -Seconds 5
                    $next = Invoke-FixturePost $path @{action="frame";afterSequence=$result.sequence;previousFrame=$next.frameId}
                    if ($next.error -or !$next.frameId -or $next.activeTab -ne $result.activeTab -or $next.sequence -ne $result.sequence) {
                        throw "Live browser lost during a long turn at $($elapsed.Elapsed): $($next.error)"
                    }
                }
                Write-Output "Long turn stream OK ($($elapsed.Elapsed))"
            }
            Write-Output "Activity stream OK"
        }
        if ($action -eq "inspect") { $inspection = $result.data }
        if ($result.error) { throw $result.error }
        if ($action -eq "frame" -and !$result.data.StartsWith("/9j/")) { throw "Expected JPEG" }
        Write-Output "$action OK $($result.data.Length)"
    }
    $originalPath = $path
    $controlChat = (Invoke-FixturePost "projects/$project/chats" @{title="Control fixture"}).id
    $path = "projects/$project/chats/$controlChat/browser/$controlChat"
    $request = [guid]::NewGuid()
    $null = Invoke-FixtureAgent @{action="open"}
    $nodes = (Invoke-FixtureAgent @{action="inspect"}).data | ConvertFrom-Json
    if ((Invoke-FixtureAgent @{action="requestControl";controlId=$request}).error) { throw "Control request failed" }
    if (!(Invoke-FixturePost $path @{action="take";controlId=[guid]::NewGuid()}).error) { throw "Foreign request accepted" }
    $owner = (Invoke-FixturePost $path @{action="take";controlId=$request}).lease
    if (!$owner -or !(Invoke-FixtureAgent @{action="read"}).error) { throw "Agent was not paused" }
    if (!(Invoke-FixturePost $path @{action="take";controlId=$request}).error) { throw "Second owner accepted" }
    $null = Invoke-FixturePost $path @{action="detach";controlId=$request;lease=$owner}
    $newOwner = (Invoke-FixturePost $path @{action="take";controlId=$request}).lease
    if (!$newOwner -or $newOwner -eq $owner) { throw "Reattach failed" }
    $secret = "fixture-" + [guid]::NewGuid()
    foreach ($inputCommand in @(
        @{action="click";x=$nodes[2].x;y=$nodes[2].y},
        @{action="text";text=$secret},
        @{action="key";text="Tab"},
        @{action="resume"}
    )) {
        $inputCommand.controlId = $request
        $inputCommand.lease = $newOwner
        if ((Invoke-FixturePost $path $inputCommand).error) { throw "Control command failed: $($inputCommand.action)" }
    }
    if ((Invoke-FixtureAgent @{action="finishControl";controlId=$request}).error) { throw "Return failed" }
    if (!(Invoke-FixtureAgent @{action="click";x=0.3;y=0.3}).error) { throw "Missing inspection guard" }
    if ((Invoke-FixtureAgent @{action="inspect"}).error) { throw "Inspection failed" }
    if ((Invoke-FixtureAgent @{action="read"}).data -notmatch "Password received") { throw "Password field did not receive input" }
    if (!(Invoke-FixturePost $path @{action="take";controlId=$request}).error) { throw "Stale request accepted" }
    if ((Invoke-FixturePost $path @{action="history"}).data.Contains($secret)) { throw "Input recorded" }
    if (!(Invoke-FixtureAgent @{action="evidence"}).error) { throw "Evidence accepted after typing" }
    $null = Invoke-FixturePost $path @{action="close"}
    $null = Invoke-FixtureAgent @{action="open"}
    $request = [guid]::NewGuid()
    $null = Invoke-FixtureAgent @{action="requestControl";controlId=$request}
    $null = Invoke-FixturePost $path @{action="take";controlId=$request}
    $null = Invoke-FixtureAgent @{action="cancelControl";controlId=$request}
    if ((Invoke-FixturePost $path @{action="status"}).agentSession) { throw "Cancelled browser remained live" }
    if ((Invoke-FixtureAgent @{action="open"}).error) { throw "Cancellation left an orphaned pause" }
    $null = Invoke-FixturePost $path @{action="close"}
    $null = Invoke-FixtureAgent @{action="open"}
    $nodes = (Invoke-FixtureAgent @{action="inspect"}).data | ConvertFrom-Json
    $filled = Invoke-FixtureAgent @{action="fill";reference=$nodes[1].ref;text="fixture"}
    if ($filled.error) { throw "Fill after automatic capture failed: $($filled.error)" }
    if (!(Invoke-FixtureAgent @{action="evidence"}).error) { throw "Evidence accepted after agent input" }
    $null = Invoke-FixturePost $path @{action="close"}
    $path = $originalPath
    Write-Output "Control request, lease isolation, input and return OK"
}
finally {
    $env:AI_BROWSER_PUBLIC_WEB = $oldWeb
    $env:AI_BROWSER_TEST_PORT = $oldPort
    $listener.Stop()
    $trap.Stop()

    $env:AI_BROWSER_ENABLED = $old
    if ($AttachDesktop -and $desktop -and !$desktop.HasExited) { $desktop.Kill($true); $desktop.WaitForExit() }
    if (!$server.HasExited) { $server.Kill($true); $server.WaitForExit() }
    Write-Output "Logs and test data in $root"
    if ($fixtureJob) { Remove-Job $fixtureJob -Force }
}
