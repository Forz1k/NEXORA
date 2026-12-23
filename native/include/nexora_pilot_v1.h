#ifndef NEXORA_PILOT_V1_H
#define NEXORA_PILOT_V1_H
#include <stdint.h>
#ifdef __cplusplus
extern "C" {
#endif
/* No pointers retained or returned. Output structures are written only on status 0.
 * ABI: Win-x64 default C alignment. Status: 0 OK, 1 invalid argument/frame,
 * 2 unsupported, 3 unavailable, 4 caught Rust panic.
 * See docs/FFI_CONTRACT.md before making any calls. */
typedef struct nexora_scan_result_v1 {
    uint32_t size, flags, visited, eligible_files, skipped, reserved0;
    uint64_t logical_bytes;
} nexora_scan_result_v1;
typedef struct nexora_telemetry_result_v1 {
    uint32_t size, valid;
    uint64_t monotonic_100ns;
    uint32_t logical_cpus, reserved0;
    uint64_t idle_100ns, kernel_100ns, user_100ns;
    uint64_t physical_total_bytes, physical_available_bytes;
    uint64_t process_cpu_100ns, process_working_set_bytes, process_private_bytes;
    uint64_t process_read_transfer_bytes, process_write_transfer_bytes;
} nexora_telemetry_result_v1;
uint32_t nexora_abi_version(void);
int32_t nexora_validate_batch_v1(const uint8_t *, uint32_t, uint8_t *, uint32_t);
/* Additive read-only format check; result written only on status 0.
 * Name: ASCII leaf 1..256 bytes. Input: up to 32 MiB, null only if size 0.
 * IDs: 1 MSI, 2 app dump, 3 wallpaper PNG, 4 Firefox thumb PNG,
 * 5 MSBuild, 6 HotSpot. Dimensions only for successful PNG (ID 3). */
typedef struct nexora_asset_validation_v1 {
    uint32_t size, accepted, width, height;
} nexora_asset_validation_v1;
int32_t nexora_validate_asset_v1(uint32_t, const uint8_t *, uint32_t,
    const uint8_t *, uint32_t, nexora_asset_validation_v1 *, uint32_t);
/* Windows, caller-selected and exact image/generation. Local UTF-16 path, 7..350
 * units. Read-only and same account/session. Size 32; result only on status 0. */
typedef struct nexora_game_process_observation_v1 {
    uint32_t size, pid, session, priority;
    uint64_t creation_filetime, cpu_time_100ns;
} nexora_game_process_observation_v1;
int32_t nexora_observe_game_process_v1(uint32_t, uint64_t, const uint16_t *, uint32_t,
    nexora_game_process_observation_v1 *, uint32_t);
/* V13: equivalent checks with one well-formed UTF-16 leaf (1..255 units).
 * No path separators, ADS, edge whitespace, control/bidi marks, or device names. */
int32_t nexora_validate_asset_utf16_v2(uint32_t, const uint16_t *, uint32_t,
    const uint8_t *, uint32_t, nexora_asset_validation_v1 *, uint32_t);
int32_t nexora_scan_v1(const uint16_t *, uint32_t, uint32_t, nexora_scan_result_v1 *, uint32_t);
int32_t nexora_telemetry_v1(nexora_telemetry_result_v1 *, uint32_t);
/* Additive scanner exports: base ABI version remains 1.0; require all four
 * exports to enable cursor mode. States: 0 More, 1 Complete, 2 Limit,
 * 3 Cancelled (including deadline). Status 5 means busy. */
typedef struct nexora_scan_progress_v2 {
    uint32_t size, state;
    uint64_t visited, eligible_files, logical_bytes;
    uint64_t skipped_by_policy, inaccessible, directories_visited, enumeration_errors;
} nexora_scan_progress_v2;
int32_t nexora_scan_open_v2(const uint16_t *, uint32_t, uint64_t, uint32_t, uint64_t *);
int32_t nexora_scan_next_v2(uint64_t, uint32_t, nexora_scan_progress_v2 *, uint32_t);
int32_t nexora_scan_cancel_v2(uint64_t);
int32_t nexora_scan_close_v2(uint64_t);
/* V14 preview metadata observations only. No path except on open,
 * no read authority, no deletion or mutation capability in results.
 * Row: 144 bytes. Progress: 72 bytes. Only rows_written are initialized. */
typedef struct nexora_preview_plan_row_v1 {
    uint64_t file_id, logical_bytes, modified_100ns;
    uint32_t volume, reserved;
    uint8_t name[112];
} nexora_preview_plan_row_v1;
typedef struct nexora_preview_plan_progress_v1 {
    nexora_scan_progress_v2 summary;
    uint32_t rows_written, reserved;
} nexora_preview_plan_progress_v1;
int32_t nexora_preview_plan_open_v1(const uint16_t *, uint32_t, uint64_t, uint64_t, uint64_t *);
/* V16, read-only: 0=owned MP4, 2=completed MSI logs, 3=application minidumps;
 * V17: 12=canonical MSBuildTemp completed reports, 13=completed Temp HotSpot reports.
 * V18: 15=Firefox page thumbnail cache observations (up to 8192 entries and 64 MiB verified input).
 * V18: 16=owned rotated NEXORA log only (4096 entries); never the active journal.
 * Reuses bounded v1 rows; name is ASCII, zero-padded to 112. */
int32_t nexora_rule_plan_open_v2(const uint16_t *, uint32_t, uint64_t, uint64_t, uint32_t, uint64_t *);
int32_t nexora_preview_plan_next_v1(uint64_t, uint32_t, nexora_preview_plan_row_v1 *, uint32_t,
    nexora_preview_plan_progress_v1 *, uint32_t);

#ifdef __cplusplus
}
#endif
#endif
