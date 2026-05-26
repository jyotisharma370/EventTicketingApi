$ErrorActionPreference = 'Stop'
$base = 'http://localhost:5000'
$pass = 0; $fail = 0
function Assert($name, $expected, $actual, $detail = '') {
    if ($expected -eq $actual) {
        Write-Host "PASS  $name  ($actual)" -ForegroundColor Green
        $script:pass++
    } else {
        Write-Host "FAIL  $name  expected=$expected actual=$actual  $detail" -ForegroundColor Red
        $script:fail++
    }
}
function Send($method, $path, $body = $null) {
    $args = @{
        Uri = "$base$path"
        Method = $method
        UseBasicParsing = $true
        SkipHttpErrorCheck = $true
        TimeoutSec = 10
    }
    if ($body) {
        $args.Body = ($body | ConvertTo-Json)
        $args.ContentType = 'application/json'
    }
    $r = Invoke-WebRequest @args
    # PowerShell 7 sometimes returns .Content as a byte[] for non-2xx responses
    # even when the body is text. Wrap in a writable object normalised to a string.
    $content = $r.Content
    if ($content -is [byte[]]) {
        $content = [System.Text.Encoding]::UTF8.GetString($content)
    }
    [pscustomobject]@{
        StatusCode = $r.StatusCode
        Headers    = $r.Headers
        Content    = $content
    }
}

Write-Host "`n=== 1. GET event details ===" -ForegroundColor Cyan
$r = Send GET '/api/events/1'
Assert "GET /api/events/1 returns 200" 200 $r.StatusCode
$ev = $r.Content | ConvertFrom-Json
Write-Host "  initial counts: avail=$($ev.availableCount) reserved=$($ev.reservedCount) sold=$($ev.soldCount)"
$startAvailable = $ev.availableCount

Write-Host "`n=== 2. GET missing event -> 404 ===" -ForegroundColor Cyan
$r = Send GET '/api/events/999'
Assert "GET /api/events/999 returns 404" 404 $r.StatusCode
$body = $r.Content | ConvertFrom-Json
Assert "404 carries problem-details title" 'Event not found' $body.title

Write-Host "`n=== 3. Reserve with missing holderName -> 400 ===" -ForegroundColor Cyan
$r = Send POST '/api/events/1/reserve' @{ holderName = '' }
Assert "empty holderName returns 400" 400 $r.StatusCode

Write-Host "`n=== 4. Reserve with whitespace holderName -> 400 ===" -ForegroundColor Cyan
$r = Send POST '/api/events/1/reserve' @{ holderName = '   ' }
Assert "whitespace holderName returns 400" 400 $r.StatusCode

Write-Host "`n=== 5. Reserve on missing event -> 404 ===" -ForegroundColor Cyan
$r = Send POST '/api/events/999/reserve' @{ holderName = 'Alice' }
Assert "reserve on missing event returns 404" 404 $r.StatusCode

Write-Host "`n=== 6. Reserve happy path -> 201 ===" -ForegroundColor Cyan
$r = Send POST '/api/events/1/reserve' @{ holderName = 'Alice' }
Assert "valid reserve returns 201" 201 $r.StatusCode
$ticket = $r.Content | ConvertFrom-Json
Assert "ticket status = Reserved" 'Reserved' $ticket.status
Assert "ticket holderName = Alice" 'Alice' $ticket.holderName
$loc = $r.Headers.Location
Write-Host "  Location header: $loc"
if (-not $loc) { $fail++; Write-Host "FAIL  Location header missing" -ForegroundColor Red }
$aliceTicketId = $ticket.id

Write-Host "`n=== 7. Counts reflect reservation ===" -ForegroundColor Cyan
$r = Send GET '/api/events/1'
$ev = $r.Content | ConvertFrom-Json
Assert "available decreased by 1" ($startAvailable - 1) $ev.availableCount
Assert "reserved increased by 1" 1 $ev.reservedCount

Write-Host "`n=== 8. Purchase by WRONG holder -> 409 ===" -ForegroundColor Cyan
$r = Send POST "/api/tickets/$aliceTicketId/purchase" @{ holderName = 'Mallory' }
Assert "wrong-holder purchase returns 409" 409 $r.StatusCode

Write-Host "`n=== 9. Purchase missing ticket -> 404 ===" -ForegroundColor Cyan
$r = Send POST '/api/tickets/99999/purchase' @{ holderName = 'Alice' }
Assert "purchase on missing ticket returns 404" 404 $r.StatusCode

Write-Host "`n=== 10. Purchase by correct holder -> 200 ===" -ForegroundColor Cyan
$r = Send POST "/api/tickets/$aliceTicketId/purchase" @{ holderName = 'Alice' }
Assert "correct-holder purchase returns 200" 200 $r.StatusCode
$ticket = $r.Content | ConvertFrom-Json
Assert "ticket status = Sold" 'Sold' $ticket.status

Write-Host "`n=== 11. Re-purchase a Sold ticket -> 409 ===" -ForegroundColor Cyan
$r = Send POST "/api/tickets/$aliceTicketId/purchase" @{ holderName = 'Alice' }
Assert "repurchase returns 409" 409 $r.StatusCode

Write-Host "`n=== 12. Counts: sold tally went up ===" -ForegroundColor Cyan
$r = Send GET '/api/events/1'
$ev = $r.Content | ConvertFrom-Json
Assert "sold count = 1" 1 $ev.soldCount

Write-Host "`n=== 13. CONCURRENCY: drain to 1 seat, then race 20 reservers ===" -ForegroundColor Cyan
# Drain so exactly 1 seat remains Available.
while ($ev.availableCount -gt 1) {
    $r = Send POST '/api/events/1/reserve' @{ holderName = "drain-$($ev.availableCount)" }
    if ($r.StatusCode -ne 201) {
        Write-Host "FAIL  drain reservation got $($r.StatusCode), aborting concurrency test" -ForegroundColor Red
        $fail++
        return
    }
    $r2 = Send GET '/api/events/1'
    $ev = $r2.Content | ConvertFrom-Json
}
Write-Host "  drained to: avail=$($ev.availableCount) reserved=$($ev.reservedCount) sold=$($ev.soldCount)"
Assert "drained to exactly 1 available" 1 $ev.availableCount

# Fire N reservations in parallel against the single remaining seat.
$N = 20
Write-Host "  firing $N concurrent reserve requests..."
$jobs = 1..$N | ForEach-Object {
    Start-ThreadJob -ArgumentList $_ -ScriptBlock {
        param($i)
        try {
            $r = Invoke-WebRequest `
                -Uri 'http://localhost:5000/api/events/1/reserve' `
                -Method POST `
                -ContentType 'application/json' `
                -Body (@{ holderName = "racer-$i" } | ConvertTo-Json) `
                -UseBasicParsing -SkipHttpErrorCheck -TimeoutSec 30
            [pscustomobject]@{ Racer = $i; Status = $r.StatusCode; Body = $r.Content }
        } catch {
            [pscustomobject]@{ Racer = $i; Status = -1; Body = $_.Exception.Message }
        }
    }
}
$results = $jobs | Wait-Job | Receive-Job
$jobs | Remove-Job

$success = @($results | Where-Object Status -eq 201)
$conflict = @($results | Where-Object Status -eq 409)
$other    = @($results | Where-Object { $_.Status -ne 201 -and $_.Status -ne 409 })

Write-Host "  results: 201=$($success.Count)  409=$($conflict.Count)  other=$($other.Count)"
foreach ($o in $other) { Write-Host "    UNEXPECTED  racer=$($o.Racer) status=$($o.Status) body=$($o.Body)" -ForegroundColor Yellow }

Assert "exactly ONE racer got 201"     1               $success.Count
Assert "the other 19 got 409"          ($N - 1)        $conflict.Count
Assert "no unexpected status codes"    0               $other.Count

# And the winning ticket actually belongs to one specific racer.
if ($success.Count -eq 1) {
    $winner = $success[0].Body | ConvertFrom-Json
    Write-Host "  winner: ticket #$($winner.id), holder=$($winner.holderName)"
    Assert "winner has Reserved status" 'Reserved' $winner.status
}

Write-Host "`n=== 14. Event is now sold out -> further reserve = 409 ===" -ForegroundColor Cyan
$r = Send POST '/api/events/1/reserve' @{ holderName = 'TooLate' }
Assert "sold-out reserve returns 409" 409 $r.StatusCode

Write-Host ""
Write-Host "========================================" -ForegroundColor Cyan
Write-Host "  PASSED: $pass    FAILED: $fail" -ForegroundColor $(if ($fail -eq 0) { 'Green' } else { 'Red' })
Write-Host "========================================" -ForegroundColor Cyan
if ($fail -gt 0) { exit 1 } else { exit 0 }
