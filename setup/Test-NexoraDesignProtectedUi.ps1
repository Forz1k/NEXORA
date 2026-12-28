[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
if(!$IsWindows -or ![Environment]::Is64BitProcess -or $env:GITHUB_ACTIONS -cne 'true' -or
 $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:RUNNER_OS -cne 'Windows' -or $env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA' -or
 $env:GITHUB_REF -cne 'refs/heads/design/liquid-reference-rc' -or $env:GITHUB_EVENT_NAME -cne 'push' -or $env:GITHUB_SHA -cnotmatch '^[0-9a-f]{40}$'){
 throw 'Exact isolated hosted design push required'
}
$evt=Get-Content -Raw -LiteralPath $env:GITHUB_EVENT_PATH | ConvertFrom-Json
if($evt.repository.full_name -cne $env:GITHUB_REPOSITORY -or $evt.ref -cne $env:GITHUB_REF -or $evt.after -cne $env:GITHUB_SHA -or $evt.deleted -ne $false -or
 (git rev-parse HEAD).Trim() -cne $env:GITHUB_SHA -or (git status --porcelain --untracked-files=no)){throw 'Checkout does not match push'}
function Checked([string]$tool,[string[]]$argv){& $tool @argv | Out-Host;if($LASTEXITCODE -ne 0){throw "$tool failed: $LASTEXITCODE"}}
Checked dotnet @('run','--project','tests/AuroraBridge','-c','Release')
Checked dotnet @('run','--project','tests/Connect/ProtocolChecks','-c','Release')
Checked dotnet @('build','src/Nexora.App','-c','Release','-warnaserror')
$exe=(Resolve-Path 'src/Nexora.App/bin/Release/net10.0-windows/Nexora.exe').Path
$temp=[IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath([IO.Path]::GetTempPath()))
function Plain([string]$dir){for($p=[IO.DirectoryInfo]::new($dir);$null -ne $p;$p=$p.Parent){if(!$p.Exists -or ($p.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Invalid fixture ancestor'}}}
function Idle(){if(@(Get-Process -Name Nexora,nexora-host,Nexora.Connect,notepad -ErrorAction SilentlyContinue).Count){throw 'Unexpected process on disposable runner'}}
function Fresh([string]$prefix){Plain $temp;$dir=Join-Path $temp ($prefix+[Guid]::NewGuid().ToString('N'));if(Test-Path -LiteralPath $dir){throw 'Scratch is not fresh'};return $dir}
function Receipt([string]$dir,[string]$name){Plain $dir;$f=Get-Item -LiteralPath (Join-Path $dir $name);if($f.PSIsContainer -or ($f.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $f.Length -le 0 -or $f.Length -gt 2097152){throw 'Invalid synthetic receipt'};return $f.FullName}
function RunOwned([string]$dir,[string]$verb,[string]$marker,[string]$report,[int]$limit){
 Idle
 $p=Start-Process -FilePath $exe -ArgumentList @($verb,'--data-dir',('"'+$dir+'"')) -PassThru
 try{
  if(!$p.WaitForExit($limit) -or $p.ExitCode -ne 0){throw "Owned test failed: $verb"}
  $log=Receipt $dir 'nexora.log';if(!(Select-String -Quiet -LiteralPath $log -Pattern (' '+$marker+'$'))){throw "Missing terminal marker: $verb"}
  $r=Get-Content -Raw -LiteralPath (Receipt $dir $report)|ConvertFrom-Json
  if($r.commit -cne $env:GITHUB_SHA -or $r.physical -ne $false){throw "Wrong evidence identity: $verb"}
  return $r
 }finally{if(!$p.HasExited){$p.Kill();if(!$p.WaitForExit(5000)){throw 'Owned process did not stop'}};$p.Dispose();Idle}
}
function Has([object]$r,[string[]]$required){foreach($c in $required){if($r.checks -cnotcontains $c){throw "Missing required case: $c"}}}
$dir=Fresh 'NEXORA-aurora-workflow-'
$r=RunOwned $dir '--qa-aurora-workflow-hosted' 'aurora_workflow_studio_hosted_verified' 'aurora-workflow-result.json' 120000
if(!$r.actualWpfControls -or $r.crossRust -or !$r.explicitRunConsent -or $r.automaticRun -or !$r.exactOwnedNavigationOnly -or $r.provider -or $r.microphone -or $r.privateTextLogged){throw 'V62 scope mismatch'}
Has $r @('explicit locally confirmed navigation-only Run terminal','existing exact two navigation steps ran once after local Run','catalog remove/re-add/ABA invalidated pending review')
Write-Host "V62_WPF_RECEIPT=PASS;checks=$($r.count);provider=false;microphone=false;auto=false"
$dir=Fresh 'NEXORA-local-workflow-'
$r=RunOwned $dir '--qa-local-workflow-hosted' 'local_workflow_studio_hosted_verified' 'workflow-result.json' 150000
if(!$r.actualWpfControls -or !$r.actualFixedNotepad -or !$r.exactOwnedNormalClose -or !$r.persistentRecipes -or $r.automaticWrites -or $r.remote -or $r.userProfile){throw 'V58 scope mismatch'}
Has $r @('actual automation hub opens the durable workflow editor','global cancel stops pending delay','explicit cancellation leaves completed route and no launch','explicit local profile recipe save','exact durable typed bytes written only by Save')
$catalog=Receipt $dir 'local-workflows.json';$settings=Receipt $dir 'settings.json'
$a=(Get-FileHash -LiteralPath $catalog).Hash;$b=(Get-FileHash -LiteralPath $settings).Hash
if($r.catalogSha256 -cne $a -or $r.settingsSha256 -cne $b){throw 'Incorrect durable before hashes'}
$r2=RunOwned $dir '--qa-local-workflow-reopen' 'local_workflow_reopen_hosted_verified' 'workflow-reopen-result.json' 45000
Has $r2 @('fresh explicit review required after restart','reopened decline did not write or execute')
if(!$r2.freshProcess -or $r2.automaticLaunch -or $r2.persistentConsent -or $r2.catalogSha256 -cne $a -or $r2.settingsSha256 -cne $b -or
 (Get-FileHash -LiteralPath $catalog).Hash -cne $a -or (Get-FileHash -LiteralPath $settings).Hash -cne $b){throw 'Durable review/reopen changed data'}
Write-Host "V58_WPF_RECEIPT=PASS;checks=$($r.count);reopen=$($r2.count);fixedOwnedNormalClose=true"
$dir=Fresh 'NEXORA-aurora-appearance-'
$r=RunOwned $dir '--qa-aurora-appearance-hosted' 'aurora_appearance_studio_hosted_verified' 'aurora-appearance-studio-result.json' 120000
if(!$r.actualStudioControls -or !$r.syntheticOwnerPeer -or $r.actualAuroraDesktop -or $r.provider -or $r.microphone){throw 'V52 scope mismatch'}
Has $r @('no_connection_before_explicit_receive','one_explicit_existing_appearance_commit','existing_undo_exact_preferences')
Write-Host "V52_WPF_RECEIPT=PASS;checks=$($r.checkedScenarios);undo=true"
$dir=Fresh 'NEXORA-note-widget-'
$r=RunOwned $dir '--qa-note-widget-hosted' 'desktop_note_studio_hosted_verified' 'note-studio-result.json' 90000
if(!$r.actualOwnedModal -or !$r.modalDefaultCancel -or $r.modalContainsPrivateText -or !$r.defaultHidden -or !$r.localConsent -or !$r.editRevoke -or !$r.hideRevoke -or !$r.layoutRevoke -or !$r.profileUntouched){throw 'Note authorisation mismatch'}
if(!(Select-String -Quiet -LiteralPath (Receipt $dir 'nexora.log') -Pattern ' desktop_note_worker_owned_hosted_verified$')){throw 'Missing note worker marker'}
$n=Get-Content -Raw -LiteralPath (Receipt $dir 'note-worker-result.json')|ConvertFrom-Json
if($n.commit -cne $env:GITHUB_SHA -or $n.physical -ne $false -or !$n.expiry -or !$n.workerReadOnly -or !$n.disposed){throw 'Worker scope mismatch'}
Write-Host 'NOTE_WPF_RECEIPT=PASS;explicitConsent=true;expiry=true;physical=false'

$dir=Fresh 'NEXORA-aurora-proposal-'
Idle
$p=Start-Process -FilePath $exe -ArgumentList @('--qa-aurora-proposal-studio-hosted','--data-dir',('"'+$dir+'"')) -PassThru
try{
 $completed=$p.WaitForExit(120000)
 if(!$completed -or $p.ExitCode -ne 0){
  # Do not output exception messages, fixture paths, code or proposal text.
  # The exact QA process can fail before creating its isolated directory.
  $exit=if($completed){$p.ExitCode}else{-1}
  $created=Test-Path -LiteralPath $dir -PathType Container
  $type='NO_ERROR_RECEIPT';$step='UNCLASSIFIED'
  if($created -and (Test-Path -LiteralPath (Join-Path $dir 'aurora-proposal-error.txt') -PathType Leaf)){
   try{
    $first=Get-Content -LiteralPath (Receipt $dir 'aurora-proposal-error.txt') -TotalCount 1
    $type='UNCLASSIFIED'
    foreach($known in @('System.InvalidOperationException','System.IO.IOException','System.IO.FileNotFoundException',
      'System.ArgumentException','System.TimeoutException','System.UnauthorizedAccessException','System.Windows.Markup.XamlParseException',
      'System.NullReferenceException','System.Security.Cryptography.CryptographicException','System.Net.Sockets.SocketException')){
     if($first -cmatch ('^'+[regex]::Escape($known)+':')){$type=$known;break}
    }
    # Match the entire first line against fixed existing test assertions.
    # Never echo exception text, paths, codes, or unmatched content.
    $steps=[ordered]@{
     'visible masked input and read-only no-undo preview'='VISIBLE_MASKED_CONTROLS'
     'exact preview, no connection before Send'='PREVIEW_BEFORE_SEND'
     'authenticated comparison ticket'='AUTH_TICKET'
     'primary dispatcher stays alive while protected fixtures are hidden'='PRIMARY_DISPATCHER'
     'existing owned Studio HWND'='OWNED_HWND'
     'fixed Aurora route opens the same actual Studio with no send'='AURORA_SAME_HWND'
     'first typed route'='AURORA_FIRST'
     'repeat on same Studio'='AURORA_REPEAT'
     'old close byte terminal after repeated navigation'='AURORA_TERMINAL_CLOSE'
     'Aurora route preserves already displayed inert synthetic reply without re-opening'='AURORA_VISIBLE_REPLY_PRESERVE'
     'repeat route is not issued during text editing'='AURORA_NOT_TEXT_EDITING'
     'unrelated disabled widget controls do not block Aurora route'='AURORA_WIDGET_INDEPENDENT'
     'Aurora route preserves unrelated local workflow review'='AURORA_PRESERVE_WORKFLOW_REVIEW'
     'Aurora route preserves prepared proposal'='AURORA_PRESERVE_PREVIEW'
     'Aurora route preserves active synthetic session'='AURORA_PRESERVE_SESSION'
     'Aurora route preserves unrelated prepared note draft'='AURORA_PRESERVE_NOTE_DRAFT'
     'Aurora draft refusals did not initiate send or leave a pending offer'='AURORA_REFUSAL_NO_SEND'
     'clean material page has normal private route availability'='MATERIAL_CLEAN_ROUTE_AVAILABLE'
     'actual dirty material disables shared private navigation'='MATERIAL_DIRTY_FENCE'
     'all typed routes preserve actual material draft and saved options'='MATERIAL_ALL_ROUTES_PRESERVED'
     'manual material Cancel retains existing behavior and restores navigation'='MATERIAL_CANCEL_CLEAR'
     'actual typed widget editor opens same HWND'='WIDGET_SAME_HWND'
     'first typed widget route'='WIDGET_FIRST'
     'repeat same widget editor'='WIDGET_REPEAT'
     'widget route keeps terminal close'='WIDGET_TERMINAL_CLOSE'
     'editor route must not save layout, board or mutate desktop widgets'='WIDGET_NO_MUTATION'
     'unknown, EOF, stale host and terminal close fence widget route'='WIDGET_STALE_FENCE'
     'without a bound widget handler, unknown navigation ends old reader'='WIDGET_LEGACY_FENCE'
     'disabled Studio rejects widget navigation'='WIDGET_DISABLED_FENCE'
     'fixture starts without protected draft'='DRAFT_BOUNDARY_EMPTY'
     'preserve genuine local review ticket'='PRESERVE_WORKFLOW_REVIEW'
     'refuse active workflow execution'='PRESERVE_WORKFLOW_RUN'
     'preserve active Aurora session'='PRESERVE_AURORA_ACTIVE'
     'preserve Aurora preview'='PRESERVE_AURORA_PREVIEW'
     'preserve synthetic note draft'='PRESERVE_NOTE_DRAFT'
     'preserve photo decode'='PRESERVE_PHOTO_DECODE'
     'preserve real prepared synthetic photo draft without publication'='PRESERVE_PHOTO_DRAFT'
     'existing widget creator context'='CREATOR_CONTEXT'
     'preserve actual edited creator draft'='PRESERVE_CREATOR_DRAFT'
     'existing manual creator cancel preserved'='CREATOR_CANCEL'
     'protected refusal and manual cancel leave widget state unchanged'='DRAFT_NO_MUTATION'
     'preserve actual staged theme, never apply'='PRESERVE_THEME_DRAFT'
     'preserve pending care review, no scan or delete'='PRESERVE_CARE_PLAN'
     'preserve synthetic import selection without opening files'='PRESERVE_IMPORT_SELECTION'
     'preserve active staged import flag'='PRESERVE_IMPORT_ACTIVE'
     'preserve visible collection edit'='PRESERVE_COLLECTION_EDIT'
     'preserve visible collection rename'='PRESERVE_COLLECTION_RENAME'
     'manual cancellation did not leave active draft'='DRAFT_CANCEL_CLEAR'
     'fresh synthetic profile has not opened note board'='NOTES_BOARD_NOT_OPENED'
     'actual typed Notes landing opens same HWND and leaves editor gated'='NOTES_SAME_HWND_GATE'
     'first typed Notes landing'='NOTES_FIRST'
     'repeat same gated panel'='NOTES_REPEAT'
     'Notes gate keeps terminal close'='NOTES_TERMINAL_CLOSE'
     'Notes gate did not load, reveal or persist the note board'='NOTES_NO_BOARD_MUTATION'
     'unknown, EOF, stale host and terminal close fence Notes route'='NOTES_STALE_FENCE'
     'without a bound Notes handler, unknown navigation ends old reader'='NOTES_LEGACY_FENCE'
     'gated Notes route shares protected-draft refusal'='NOTES_DRAFT_FENCE'
     'bounded private fixture file'='BOUNDED_FIXTURE'
     'synthetic input not persisted or logged'='SYNTHETIC_TEXT_NOT_PERSISTED'
    }
    if($first -ceq 'System.InvalidOperationException: Proposal QA requires its own normal inactive WPF fixture.'){$step='OWNED_PROPOSAL_PRECONDITION'}
    foreach($entry in $steps.GetEnumerator()){
     if($first -ceq ('System.InvalidOperationException: Studio proposal QA: '+$entry.Key)){$step=$entry.Value;break}
    }
   }catch{$type='INVALID_ERROR_RECEIPT';$step='UNCLASSIFIED'}
  }
  Write-Host "OWNED_PROPOSAL_FAILURE=FAIL;completed=$completed;exit=$exit;fixtureCreated=$created;failureType=$type;failureStep=$step"
  throw 'Owned proposal, Notes landing and Widget editor route fixture failed'
 }
 $log=Receipt $dir 'nexora.log'
 if(!(Select-String -Quiet -LiteralPath $log -Pattern ' aurora_proposal_studio_hosted_verified$')){throw 'Missing owned proposal terminal marker'}
 $r=Get-Content -Raw -LiteralPath (Receipt $dir 'aurora-proposal-studio-result.json')|ConvertFrom-Json
 $expected=@('masked_input_preview_validation_no_connection','actual_ticket_owner_fixture_grant_encrypted_offer_receipt',
   'revocation_no_offer','bad_grant_no_offer','lost_or_bad_receipt_not_success','explicit_cancels_clears_and_no_offer',
   'profile_cancels_clears_and_no_offer','route_cancels_clears_and_no_offer','hidden_cancels_clears_and_no_offer',
   'gaming_cancels_clears_and_no_offer','locked_cancels_clears_and_no_offer','suspended_cancels_clears_and_no_offer','notifications_cancels_clears_and_no_offer',
   'reply_clear_clears_exact_plain_text','reply_collapse_clears_exact_plain_text','reply_route_clears_exact_plain_text','reply_hidden_clears_exact_plain_text',
   'reply_minimized_clears_exact_plain_text','reply_gaming_clears_exact_plain_text','reply_locked_clears_exact_plain_text','reply_suspended_clears_exact_plain_text','reply_cancel_before_grant_no_display',
   'safe_mode_disabled','readonly_disabled','owned_private_byte_pipe_reopens_same_studio_route_no_send','unknown_eof_stale_route_rejected_old_close_terminal',
   'aurora_route_preserves_drafts_reply_and_widget_independence',
   'owned_notes_landing_same_hwnd_no_board_load_reveal_or_write','notes_landing_stale_unknown_eof_terminal_legacy_and_active_draft_refused',
   'owned_widget_editor_route_same_hwnd_no_layout_board_or_desktop_mutation','widget_editor_stale_unknown_eof_terminal_disabled_refused',
   'widget_editor_preserves_active_reviews_private_drafts_and_actual_creator_edit','widget_editor_preserves_staged_theme_care_import_and_collection_edit',
   'owned_navigation_preserves_actual_material_draft_all_three_routes','synthetic_code_text_absent_from_owned_fixture_files')
 if($r.physical -ne $false -or $r.buildCommit -cne $env:GITHUB_SHA -or $r.hosted -ne $true -or $r.syntheticOwnerPeer -ne $true -or
   $r.actualStudioControls -ne $true -or $r.actualAuroraDesktop -ne $false -or $r.codeAndTextLogged -ne $false -or
   $expected.Count -ne 35 -or $r.checkedScenarios -ne $expected.Count -or ($r.checks -join ',') -cne ($expected -join ',')){throw 'Actual WPF proposal/notes/widget route evidence incomplete'}
 $t=Get-Content -Raw -LiteralPath (Receipt $dir 'aurora-proposal-studio-teardown.json')|ConvertFrom-Json
 if($t.buildCommit -cne $env:GITHUB_SHA -or $t.physical -ne $false -or $t.ownedWindows -ne 3 -or $t.closedEvents -ne 3 -or
   $t.liveOwnedHwnds -ne 0 -or $t.exitCode -ne 0){throw 'Owned Studio fixture teardown did not complete'}
 if(Test-Path (Join-Path (Split-Path $exe) 'Nexora.AuroraBridge.exe')){throw 'Studio bundled a console executable'}
 Write-Host "W28_OWNED_NAVIGATION_WPF_RECEIPT=PASS;checks=$($r.checkedScenarios);typed-private-aurora;held-private-notes-landing;typed-private-editor;preserved-drafts-and-visible-reply;actual-material-guard;own-windows=3;remaining=0;physical=NOT_RUN"
}finally{if(!$p.HasExited){$p.Kill();if(!$p.WaitForExit(5000)){throw 'Owned proposal process did not stop'}};$p.Dispose();Idle}
