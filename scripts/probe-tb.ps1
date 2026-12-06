param(
    [Parameter(Mandatory = $true, Position = 0)]
    [string]$Fen
)

$ErrorActionPreference = "Stop"
$encoded = ($Fen.Trim() -replace '\s+', '_')
$uri = "https://tablebase.lichess.ovh/standard?fen=$encoded"

try {
    $response = Invoke-WebRequest -Uri $uri -UseBasicParsing -TimeoutSec 30
} catch {
    $detail = $_.Exception.Message
    if ($_.ErrorDetails -and $_.ErrorDetails.Message) { $detail = $_.ErrorDetails.Message }
    Write-Host "The tablebase did not respond. The standard-chess API covers positions of up to 7 pieces."
    Write-Host $detail
    exit 1
}

$tb = $response.Content | ConvertFrom-Json
Write-Host "FEN:        $Fen"
Write-Host "Result:     $($tb.category)"
Write-Host "DTM:        $($tb.dtm)   (plies to mate; available up to 6 pieces)"
Write-Host "DTZ:        $($tb.dtz)   (plies to a capture, pawn move, or mate; available up to 7 pieces)"
if ($tb.checkmate) { Write-Host "Already checkmate." }
if ($tb.stalemate) { Write-Host "Already stalemate." }
Write-Host ""
Write-Host "Moves from strongest to weakest. Each category is from the opponent's side after the move:"
Write-Host "  loss = this move wins, draw = draw, win = this move loses."
Write-Host ""
$tb.moves | Select-Object -First 12 | ForEach-Object {
    $mark = ""
    if ($_.checkmate) { $mark = " checkmate" }
    if ($_.stalemate) { $mark = " stalemate" }
    "{0,-8} {1,-8} {2,-12} dtm={3} dtz={4}{5}" -f $_.uci, $_.san, $_.category, $_.dtm, $_.dtz, $mark
}
