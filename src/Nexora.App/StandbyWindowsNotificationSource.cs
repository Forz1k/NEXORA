using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Nexora.Core;
#if NEXORA_NOTIFICATION_SOURCE
using Windows.Foundation.Metadata;
using Windows.ApplicationModel;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;
#endif

namespace Nexora.App;

// In the explicit qualification build require actual process package identity
// (not a package name environment variable or the app-local SHA manifest).
// No COM activation, notification query or prompt in the ordinary build.
internal sealed class StandbyWindowsNotificationSource : IStandbyNotificationSource
{
    internal static bool Supported
    {
        get
        {
#if NEXORA_NOTIFICATION_SOURCE
            if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,19041))return false;
            uint length=0;
            if(GetCurrentPackageFullName(ref length,IntPtr.Zero)!=122||length is <2 or >512)return false;
            try
            {
                string? expectedPublisher=typeof(StandbyWindowsNotificationSource).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                    .SingleOrDefault(x=>x.Key=="NexoraNotificationPublisher")?.Value;
                if(string.IsNullOrWhiteSpace(expectedPublisher))return false;
                var identity=Package.Current.Id;
                return identity.Name=="Nexora.Standby.Notifications"&&string.Equals(identity.Publisher,expectedPublisher,StringComparison.Ordinal)&&
                    ApiInformation.IsTypePresent("Windows.UI.Notifications.Management.UserNotificationListener");
            }
            catch{return false;}
#else
            return false;
#endif
        }
    }
#if NEXORA_NOTIFICATION_SOURCE
    [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetCurrentPackageFullName(ref uint length,IntPtr name);
    private static StandbyNotificationAccess Convert(UserNotificationListenerAccessStatus status)=>status switch {
        UserNotificationListenerAccessStatus.Allowed=>StandbyNotificationAccess.Allowed,
        UserNotificationListenerAccessStatus.Denied=>StandbyNotificationAccess.Denied,
        UserNotificationListenerAccessStatus.Unspecified=>StandbyNotificationAccess.Unspecified,
        _=>StandbyNotificationAccess.Unavailable};
#endif
    // Called only by the exact hosted synthetic smoke path. Never activate
    // the listener as part of this test, even if a package somehow exists.
    internal static string VerifyUnpackagedFixture()
    {
#if NEXORA_NOTIFICATION_SOURCE
        uint length=0;
        if(GetCurrentPackageFullName(ref length,IntPtr.Zero)!=15700)
            throw new InvalidOperationException("Notification fixture unexpectedly has package identity.");
        const string compiled="true";
#else
        const string compiled="false";
#endif
        if(Supported||new StandbyWindowsNotificationSource().Status()!=StandbyNotificationAccess.Unavailable)
            throw new InvalidOperationException("Unpackaged notification source incorrectly available.");
        return "compiled="+compiled+";source=unavailable;prompt=not_run;query=not_run";
    }
    public StandbyNotificationAccess Status()
    {
#if NEXORA_NOTIFICATION_SOURCE
        if(!Supported)return StandbyNotificationAccess.Unavailable;
        try{return Convert(UserNotificationListener.Current.GetAccessStatus());}
        catch{return StandbyNotificationAccess.Unavailable;}
#else
        return StandbyNotificationAccess.Unavailable;
#endif
    }
    public Task<StandbyNotificationAccess> RequestAccessFromUiAsync(CancellationToken token)
    {
#if NEXORA_NOTIFICATION_SOURCE
        if(!Supported||Application.Current?.Dispatcher.CheckAccess()!=true||Application.Current.MainWindow?.IsActive!=true||
            Status()!=StandbyNotificationAccess.Unspecified)
            return Task.FromResult(Status());
        return Request(token);
#else
        return Task.FromResult(StandbyNotificationAccess.Unavailable);
#endif
    }
#if NEXORA_NOTIFICATION_SOURCE
    private static async Task<StandbyNotificationAccess> Request(CancellationToken token)=>
        Convert(await UserNotificationListener.Current.RequestAccessAsync().AsTask(token));
#endif
    public Task<ImmutableArray<StandbyNotificationCount>> ReadCountsAsync(ImmutableArray<string> allowlist,CancellationToken token)
    {
#if NEXORA_NOTIFICATION_SOURCE
        if(!StandbyNotificationSelection.ValidIds(allowlist)||token.IsCancellationRequested||Status()!=StandbyNotificationAccess.Allowed)
            return Task.FromException<ImmutableArray<StandbyNotificationCount>>(new InvalidOperationException("Notification access unavailable."));
        return Read(allowlist,token);
#else
        return Task.FromException<ImmutableArray<StandbyNotificationCount>>(new InvalidOperationException("Notification source unavailable."));
#endif
    }
#if NEXORA_NOTIFICATION_SOURCE
    private async Task<ImmutableArray<StandbyNotificationCount>> Read(ImmutableArray<string> allowlist,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // OS query is broad; only inspect per-record source AUMID, never its
        // content, title, action arguments, image, time or other fields.
        var listener=UserNotificationListener.Current;
        if(Convert(listener.GetAccessStatus())!=StandbyNotificationAccess.Allowed)throw new InvalidOperationException("Notification access unavailable.");
        var records=await listener.GetNotificationsAsync(NotificationKinds.Toast).AsTask(token);
        token.ThrowIfCancellationRequested();
        if(Convert(listener.GetAccessStatus())!=StandbyNotificationAccess.Allowed||records.Count>StandbyNotificationSelection.MaximumToasts)
            throw new InvalidOperationException("Notification metadata unavailable.");
        IEnumerable<string> Identities()
        {
            foreach(var record in records)
            {
                token.ThrowIfCancellationRequested();
                yield return record.AppInfo.AppUserModelId;
            }
        }
        var result=StandbyNotificationSelection.Group(allowlist,Identities());
        if(Convert(listener.GetAccessStatus())!=StandbyNotificationAccess.Allowed)throw new InvalidOperationException("Notification permission changed.");
        return result;
    }
#endif
}
