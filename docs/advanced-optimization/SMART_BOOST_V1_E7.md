# Smart Boost V1 E7 — Hardware Health

Stacked on verified E6 ef4a606dc7d536ed3f9cdc4fbed5c38968506444. Draft, not a release.

Monitor → Overview → Hardware Health. Explicit read-only snapshot, no background health polling or new dependency/driver. CPU topology uses existing CPU Sets reader; RAM uses existing resource source; GPU uses the existing single-flight NVML ordinal 0 broker with freshness validation. No CPU temperature, GPU model-specific thermal limits, stable GPU identity, or throttle diagnosis inferred. Missing values stay unavailable. No health score.

The system Windows volume is derived from Environment.SystemDirectory, only a fixed drive letter. Zero-access shared handles, fixed read-only DeviceIoControl requests: one x64 VOLUME_DISK_EXTENTS mapping, IOCTL_STORAGE_PREDICT_FAILURE and StorageDeviceTemperatureProperty. Mapping checked around disk queries; no guarantee against hot-swap/ABA. Multiple extents, inaccessible or changed mapping fail closed. Disk number is an OS mapping, not persistent device identity. No arbitrary paths, raw disk data, ATA/NVMe pass-through, self-tests, repair, threshold changes, elevation or file writes. The explicit query may wake the system disk. Only a driver-reported failure prediction (not full SMART attributes) and returned temperature sensors/thresholds are interpreted. Zero prediction is not healthy certification. Unsupported data stays unknown. NVMe-specific health/SSD wear, other disks and CPU sensors remain future work.

Strict bounded parsers: 32-byte single extent, 516-byte prediction, known 40-byte temperature descriptor version and exact 24+16*N shape, <=32 unique sensor IDs, reject impossible readings and inverted thresholds. No vendor-specific payload persisted. UI scope and revision gate results. GPU and disk have existing/single-flight broker guards; timeouts bound caller waits, not completion of kernel I/O. No automatic repeat. Native hosted smoke separately logs MAPPED prediction=MEASURED/NOT_AVAILABLE temperature_sensors=N or NOT_AVAILABLE/NOT_RUN. Only present fields count as measured. Foundation fixtures validate ABI, unknown fields and warning logic. Owner-PC sensor availability, hardware performance and visual acceptance remain unqualified.

Microsoft sources:
- https://learn.microsoft.com/en-us/windows/win32/api/winioctl/ns-winioctl-volume_disk_extents
- https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/ntddstor/ni-ntddstor-ioctl_storage_predict_failure
- https://learn.microsoft.com/en-us/windows/win32/api/winioctl/ns-winioctl-storage_temperature_data_descriptor
- https://learn.microsoft.com/en-us/windows/win32/api/winioctl/ns-winioctl-storage_temperature_info
- https://learn.microsoft.com/en-us/windows/win32/api/winioctl/ne-winioctl-storage_property_id
