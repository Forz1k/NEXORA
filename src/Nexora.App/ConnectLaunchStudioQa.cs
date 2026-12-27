using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    // Actual WPF controls + fixed real normal child entry. Hosted normal
    // --owner-setup must refuse before showing UI, reading cert or binding.
    internal async Task VerifyConnectLaunchStudioAsync(string root,Func<bool> guard)
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"||
            Environment.GetEnvironmentVariable("RUNNER_OS")!="Windows"||safeMode||readOnly||desktopAllowed||desktopWidgetsReady||desktopWidgets is not null||
            !guard()||!string.Equals(Path.GetFullPath(root),store.DirectoryPath,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Expected isolated hosted Connect launch fixture.");
        var checks=new List<string>();
        var initial=prefs;byte[] before=File.ReadAllBytes(store.FilePath);
        bool packaged=ConnectPackagePin.IsPackaged(ConnectDigest);
        bool Untouched()=>initial==prefs&&File.ReadAllBytes(store.FilePath).SequenceEqual(before);
        bool NoWorker()
        {
            var processes=Process.GetProcessesByName("Nexora.Connect");
            try{return processes.Length==0;}finally{foreach(var p in processes)p.Dispose();}
        }
        void Require(bool ok,string step){if(!guard()||!ok)throw new InvalidOperationException("Connect launch QA: "+step);checks.Add(step);}
        void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task Wait(Func<bool> done,string step)
        {
            var time=Stopwatch.StartNew();while(!done()&&time.ElapsedMilliseconds<25000)await Task.Delay(20);
            Require(done(),step);
        }
        Require(NoWorker()&&connectWindow is null&&!connectOpening&&!ConnectPanel.IsExpanded,"no_auto_launch");
        SettingsNav.IsChecked=true;ConnectPanel.IsExpanded=true;ConnectPanel.BringIntoView();UpdateLayout();
        Require(ConnectPanel.IsVisible&&ConnectStart.ActualWidth>0&&ConnectMonitorStart.ActualWidth>0&&ConnectStop.ActualWidth>0&&
            !ConnectStop.IsEnabled&&ConnectStart.IsEnabled==packaged&&ConnectMonitorStart.IsEnabled==packaged&&NoWorker(),"visible_opt_in_controls_no_worker");
        try
        {
            if(!packaged)
            {
                Click(ConnectStart);Require(!connectOpening&&connectWindow is null&&NoWorker()&&Untouched(),"ordinary_unanchored_package_denied");
                Click(ConnectMonitorStart);Require(!connectOpening&&connectWindow is null&&NoWorker()&&Untouched(),"windowed_unanchored_package_denied");
            }
            else
            {
                Click(ConnectStart);Require(connectOpening&&!ConnectStart.IsEnabled&&ConnectStop.IsEnabled,"real_verification_before_launch");
                long generation=connectGeneration;Click(ConnectStart);Click(ConnectMonitorStart);
                Require(connectGeneration==generation,"repeated_open_refused");
                Click(ConnectStop);await Wait(()=>!connectOpening,"owner_cancels_pending_verification");
                Require(connectWindow is null&&connectLastExit is null&&NoWorker()&&Untouched(),"cancel_no_child");
                Click(ConnectStart);SetWallpaperSessionLocked(true);
                await Wait(()=>!connectOpening,"lock_cancels_pending_verification");
                Require(!ConnectStart.IsEnabled&&connectWindow is null&&connectLastExit is null&&NoWorker(),"lock_no_child");
                SetWallpaperSessionLocked(false);Require(ConnectStart.IsEnabled&&NoWorker(),"unlock_no_automatic_restart");
                Click(ConnectStart);SetDesktopSuspended(true);
                await Wait(()=>!connectOpening,"sleep_cancels_pending_verification");
                Require(connectWindow is null&&connectLastExit is null&&NoWorker(),"sleep_no_child");
                SetDesktopSuspended(false);Require(ConnectStart.IsEnabled&&NoWorker(),"resume_no_automatic_restart");
                // Actual exact normal executable created suspended in the private
                // job; revoke at the same final authorization boundary used by
                // the real launcher. No executable code or listener may run.
                var prepared=ConnectPackagePin.Open(typeof(MainWindow).Assembly);
                var forced=new ConnectOwnedProcess(prepared,()=>false);
                Require(forced.JobMembershipConfirmed&&forced.StopRequested&&!forced.LaunchConfirmed,"actual_suspended_job_revoked_before_resume");
                Require(await forced.Exit.WaitAsync(TimeSpan.FromSeconds(10)) is {} killedCode &&
                    forced.TryGetExit(out int observed)&&observed==killedCode&&forced.FinishAfterExit()&&NoWorker(),
                    "actual_owned_job_forced_exit_verified");
                // Process-only inert challenge: if a child inherited this
                // nonexistent startup hook it would fail before reaching its
                // own exact CLI refusal. Restore the fixture's prior env.
                const string hookName="DOTNET_STARTUP_HOOKS";
                string? previousHook=Environment.GetEnvironmentVariable(hookName);
                string absentHook=Path.Combine(root,"nonexistent-owned-startup-hook.dll");
                Require(!File.Exists(absentHook),"inert_environment_challenge_no_code");
                Environment.SetEnvironmentVariable(hookName,absentHook);
                try
                {
                    for(int attempt=0;attempt<2;attempt++)
                    {
                        Click(ConnectStart);
                        await Wait(()=>!connectOpening&&connectWindow is null&&connectLastExit.HasValue,"actual_owned_product_exit");
                        // Production normal --owner-setup deliberately returns 3
                        // in hosted. A missing CLR/launch failure is NOT a pass.
                        Require(connectLastLaunchConfirmed&&connectLastExit==3&&NoWorker()&&ConnectStart.IsEnabled&&!ConnectStop.IsEnabled&&Untouched(),
                            "exact_normal_owner_setup_hosted_refused_before_listener_no_inherited_hook");
                    }
                }
                finally{Environment.SetEnvironmentVariable(hookName,previousHook);}
                Click(ConnectMonitorStart);
                Require(connectOpening&&!ConnectStart.IsEnabled&&!ConnectMonitorStart.IsEnabled&&ConnectStop.IsEnabled,
                    "separate_windowed_opt_in_uses_same_owned_lifecycle");
                long windowedGeneration=connectGeneration;Click(ConnectStart);Click(ConnectMonitorStart);
                Require(connectGeneration==windowedGeneration,"windowed_repeated_or_console_open_refused");
                Click(ConnectStop);await Wait(()=>!connectOpening,"owner_cancels_pending_windowed_verification");
                Require(connectWindow is null&&connectLastExit is null&&NoWorker()&&Untouched(),"windowed_cancel_no_child");
                Click(ConnectMonitorStart);
                await Wait(()=>!connectOpening&&connectWindow is null&&connectLastExit.HasValue,"actual_owned_windowed_product_exit");
                Require(connectLastLaunchConfirmed&&connectLastExit==3&&NoWorker()&&ConnectStart.IsEnabled&&ConnectMonitorStart.IsEnabled&&Untouched(),
                    "exact_normal_windowed_owner_setup_hosted_refused_before_listener");
                // Revoke between the initial launch permission and the final
                // resume boundary, while the actual proof pipe is waiting.
                int permitCount=0;
                using(var cancelledPin=ConnectPackagePin.Open(typeof(MainWindow).Assembly))
                using(var cancelledProof=ConnectOwnedProcess.VerifyHostedParentFence(cancelledPin,()=>++permitCount==1&&guard()&&ConnectAllowed))
                {
                    Require(cancelledProof.JobMembershipConfirmed&&cancelledProof.StopRequested&&!cancelledProof.LaunchConfirmed&&
                        cancelledProof.ParentProofStartReceipt=="created","actual_parent_proof_wait_created_then_revoked_before_resume");
                    Require(await cancelledProof.ParentProofCompletion.WaitAsync(TimeSpan.FromSeconds(10))!=ConnectParentProof.ServerOutcome.Verified,
                        "actual_parent_proof_wait_cancels_without_reply");
                    int? stopped=await cancelledProof.Exit.WaitAsync(TimeSpan.FromSeconds(15));
                    Require(stopped.HasValue&&cancelledProof.TryGetExit(out int stopCode)&&stopped==stopCode&&cancelledProof.FinishAfterExit()&&NoWorker()&&Untouched(),
                        "actual_parent_proof_cancel_exact_child_and_pipe_cleanup");
                }
                // Same actual normal binary and actual protected job. First
                // a same-user wrong peer (the parent PID, not created child)
                // consumes the one-shot channel and receives no job proof.
                int? wrongChildReceipt;
                using(var wrongPin=ConnectPackagePin.Open(typeof(MainWindow).Assembly))
                using(var wrongPeer=ConnectOwnedProcess.VerifyHostedParentFence(wrongPin,()=>guard()&&ConnectAllowed,foreignPeer:true))
                {
                    Require(wrongPeer.JobMembershipConfirmed&&wrongPeer.LaunchConfirmed&&wrongPeer.HostedForeignProofDenied,
                        $"actual_local_parent_proof_wrong_client_connection_denied_start_{wrongPeer.ParentProofStartReceipt}");
                    Require(true,"actual_local_parent_proof_wrong_client_connection_denied");
                    Require(await wrongPeer.ParentProofCompletion.WaitAsync(TimeSpan.FromSeconds(10))==ConnectParentProof.ServerOutcome.WrongClient,
                        "actual_wrong_client_one_shot_closed_without_reply");
                    int? rejected=await wrongPeer.Exit.WaitAsync(TimeSpan.FromSeconds(15));
                    Require(rejected.HasValue&&wrongPeer.TryGetExit(out int wrongCode)&&rejected==wrongCode,"actual_wrong_client_child_exact_signaled_exit");
                    Require(wrongPeer.FinishAfterExit(),"actual_wrong_client_child_exact_cleanup");
                    wrongChildReceipt=rejected;
                    Require(NoWorker()&&Untouched(),"actual_wrong_client_child_cleanup_before_positive");
                }
                // Actual same normal diagnostic launched with the historical
                // console flags and exact owned job. No parent proof instance.
                // Reject genuine console association before any local pipe use.
                int? attachedReceipt;
                using(var attachedPin=ConnectPackagePin.Open(typeof(MainWindow).Assembly))
                using(var attached=ConnectOwnedProcess.VerifyHostedParentFence(attachedPin,()=>guard()&&ConnectAllowed,attachedConsole:true))
                {
                    Require(attached.JobMembershipConfirmed&&attached.LaunchConfirmed&&attached.ParentProofStartReceipt=="not_requested",
                        "actual_attached_console_probe_in_owned_job_no_pipe");
                    int? receipt=await attached.Exit.WaitAsync(TimeSpan.FromSeconds(15));
                    Require(receipt.HasValue&&attached.TryGetExit(out int attachedCode)&&attachedCode==receipt,
                        "actual_attached_console_exact_signaled_exit");
                    Require(attached.FinishAfterExit()&&NoWorker()&&Untouched(),"actual_attached_console_exact_cleanup");
                    attachedReceipt=receipt;
                }
                // Positive same normal executable, same real exact job, same
                // authenticated local proof as normal startup (no user UI,
                // network listener, Host access, sample or device grant).
                using var ownerPin=ConnectPackagePin.Open(typeof(MainWindow).Assembly);
                using var ownerProof=ConnectOwnedProcess.VerifyHostedParentFence(ownerPin,()=>guard()&&ConnectAllowed);
                Require(ownerProof.JobMembershipConfirmed&&ownerProof.LaunchConfirmed,"actual_normal_parent_probe_in_owned_job");
                var serverOutcome=await ownerProof.ParentProofCompletion.WaitAsync(TimeSpan.FromSeconds(10));
                int handshakeJob=ownerProof.ParentProofJobDiagnostic;
                int? parentReceipt=await ownerProof.Exit.WaitAsync(TimeSpan.FromSeconds(15));
                Require(parentReceipt.HasValue,"actual_normal_parent_fence_signaled_receipt");
                Require(ownerProof.TryGetExit(out int parentCode)&&parentCode==parentReceipt,"actual_normal_parent_fence_exact_exit_code");
                // Do not retain an exited child merely because its diagnostic
                // denied; finish exact owned job cleanup before reporting.
                Require(ownerProof.FinishAfterExit(),"actual_normal_parent_fence_exact_cleanup");
                string childDiagnostic=NativeRuntimePeer.DescribeConnectParentCode(parentCode);
                string suspendedDiagnostic=NativeRuntimePeer.DescribeConnectParentCode(ownerProof.HostedJobSuspendedDiagnostic,true);
                string resumedDiagnostic=NativeRuntimePeer.DescribeConnectParentCode(ownerProof.HostedJobResumedDiagnostic,true);
                string wrongDiagnostic=NativeRuntimePeer.DescribeConnectParentCode(wrongChildReceipt!.Value);
                string attachedDiagnostic=NativeRuntimePeer.DescribeConnectParentCode(attachedReceipt!.Value);
                Require(parentCode==0&&serverOutcome==ConnectParentProof.ServerOutcome.Verified&&
                    NativeRuntimePeer.IsConnectConsoleDenial(attachedReceipt.Value)&&wrongChildReceipt==NativeRuntimePeer.ConnectParentDiagnosticCode(NativeRuntimePeer.ConnectParentReason.ProofUnavailable,2),
                    $"actual_normal_parent_fence_exit_{childDiagnostic};wrong_child({wrongDiagnostic});attached({attachedDiagnostic});server_start={ownerProof.ParentProofStartReceipt};server={serverOutcome};handshake_job({NativeRuntimePeer.DescribeConnectParentCode(handshakeJob,true)});parent_suspended({suspendedDiagnostic});parent_resumed({resumedDiagnostic})");
                Require(true,"actual_protected_child_missing_one_shot_proof_denied_without_network");
                Require(true,$"actual_attached_console_denial_{attachedDiagnostic}");
                Require(true,"actual_attached_console_denied_without_listener");
                Require(NoWorker(),"actual_normal_parent_fence_no_remaining_worker");
                Require(Untouched(),"actual_normal_parent_fence_profile_unchanged");
                Require(true,"actual_normal_windowed_parent_fence_verified_no_console_without_listener");


            }
            ConnectPanel.BringIntoView();UpdateLayout();
            CaptureWindow(Path.Combine(root,"connect-studio-synthetic.png"));
        }
        finally {SetWallpaperSessionLocked(false);SetDesktopSuspended(false);StopConnectOwned();}
        using var report=new FileStream(Path.Combine(root,"connect-studio-result.json"),FileMode.CreateNew);
        JsonSerializer.Serialize(report,new{physical=false,commit=Environment.GetEnvironmentVariable("GITHUB_SHA"),packaged,checks,
            actualOwnedStudioControls=true,actualNormalConnectChild=packaged,normalHostedOwnerSetupRefused=packaged,certificate=false,listener=false,phone=false,
            installedMigration=false,actualSuspendedJobForcedStop=packaged,actualOwnedNormalMonitorParentFence=packaged,localParentProofPipe=packaged,localParentWrongPeerDenied=packaged,actualWindowedNoConsoleProof=packaged,actualAttachedConsoleDenied=packaged,normalHostedWindowedSetupRefused=packaged,activeOwnerSessionLifecycle="NOT_RUN"});
    }
}
