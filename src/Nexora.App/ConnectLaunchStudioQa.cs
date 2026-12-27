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
        Require(ConnectPanel.IsVisible&&ConnectStart.ActualWidth>0&&ConnectStop.ActualWidth>0&&
            !ConnectStop.IsEnabled&&ConnectStart.IsEnabled==packaged&&NoWorker(),"visible_opt_in_controls_no_worker");
        try
        {
            if(!packaged)
            {
                Click(ConnectStart);Require(!connectOpening&&connectWindow is null&&NoWorker()&&Untouched(),"ordinary_unanchored_package_denied");
            }
            else
            {
                Click(ConnectStart);Require(connectOpening&&!ConnectStart.IsEnabled&&ConnectStop.IsEnabled,"real_verification_before_launch");
                long generation=connectGeneration;Click(ConnectStart);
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
                // Same actual normal binary, same protected creation-time job,
                // only the closed hosted parent-fence diagnostic. It cannot
                // open setup, listener, Host, grant or sample.
                using var ownerPin=ConnectPackagePin.Open(typeof(MainWindow).Assembly);
                using var ownerProof=ConnectOwnedProcess.VerifyHostedParentFence(ownerPin,()=>guard()&&ConnectAllowed);
                Require(ownerProof.JobMembershipConfirmed&&ownerProof.LaunchConfirmed,"actual_normal_parent_probe_in_owned_job");
                int? parentReceipt=await ownerProof.Exit.WaitAsync(TimeSpan.FromSeconds(15));
                Require(parentReceipt.HasValue,"actual_normal_parent_fence_signaled_receipt");
                Require(ownerProof.TryGetExit(out int parentCode)&&parentCode==parentReceipt,"actual_normal_parent_fence_exact_exit_code");
                // Do not retain an exited child merely because its diagnostic
                // denied; finish exact owned job cleanup before reporting.
                Require(ownerProof.FinishAfterExit(),"actual_normal_parent_fence_exact_cleanup");
                string childDiagnostic=NativeRuntimePeer.DescribeConnectParentCode(parentCode);
                string suspendedDiagnostic=NativeRuntimePeer.DescribeConnectParentCode(ownerProof.HostedJobSuspendedDiagnostic,true);
                string resumedDiagnostic=NativeRuntimePeer.DescribeConnectParentCode(ownerProof.HostedJobResumedDiagnostic,true);
                Require(parentCode==0,$"actual_normal_parent_fence_exit_{childDiagnostic};parent_suspended({suspendedDiagnostic});parent_resumed({resumedDiagnostic})");
                Require(NoWorker(),"actual_normal_parent_fence_no_remaining_worker");
                Require(Untouched(),"actual_normal_parent_fence_profile_unchanged");
                Require(true,"actual_normal_parent_fence_verified_without_listener");
            }
            ConnectPanel.BringIntoView();UpdateLayout();
            CaptureWindow(Path.Combine(root,"connect-studio-synthetic.png"));
        }
        finally {SetWallpaperSessionLocked(false);SetDesktopSuspended(false);StopConnectOwned();}
        using var report=new FileStream(Path.Combine(root,"connect-studio-result.json"),FileMode.CreateNew);
        JsonSerializer.Serialize(report,new{physical=false,commit=Environment.GetEnvironmentVariable("GITHUB_SHA"),packaged,checks,
            actualOwnedStudioControls=true,actualNormalConnectChild=packaged,normalHostedOwnerSetupRefused=packaged,certificate=false,listener=false,phone=false,
            installedMigration=false,actualSuspendedJobForcedStop=packaged,actualOwnedNormalMonitorParentFence=packaged,activeOwnerSessionLifecycle="NOT_RUN"});
    }
}
