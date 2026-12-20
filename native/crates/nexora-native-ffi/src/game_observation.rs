//! Optional Game Boost read-only evidence. No native priority mutation or recovery authority.

#[cfg(windows)]
use crate::UNAVAILABLE;
#[cfg(not(windows))]
use crate::UNSUPPORTED;
use crate::{INVALID, OK, boundary, disjoint, region};
use std::mem::size_of;

#[repr(C)]
#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub struct GameProcessObservationV1 {
    pub size: u32,
    pub pid: u32,
    pub session: u32,
    pub priority: u32,
    pub creation_filetime: u64,
    pub cpu_time_100ns: u64,
}

const RESULT_BYTES: u32 = size_of::<GameProcessObservationV1>() as u32;

fn valid_image(image: &[u16]) -> bool {
    let ascii_drive = |n: u16| {
        (b'A' as u16..=b'Z' as u16).contains(&n) || (b'a' as u16..=b'z' as u16).contains(&n)
    };
    image.len() >= 7
        && ascii_drive(image[0])
        && image[1] == b':' as u16
        && image[2] == b'\\' as u16
        && image[3..]
            .iter()
            .all(|&n| n >= 32 && n != b':' as u16 && n != b'/' as u16)
}

/// Compare one already selected local executable and expected process generation.
/// On any nonzero return no output is written.
///
/// # Safety
/// Caller provides an initialized immutable path of exactly path_units UTF-16 code
/// units and one aligned, exclusively writable output for the full call. Neither is retained.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nexora_observe_game_process_v1(
    pid: u32,
    creation_filetime: u64,
    image: *const u16,
    path_units: u32,
    output: *mut GameProcessObservationV1,
    result_size: u32,
) -> i32 {
    boundary(|| {
        if result_size != RESULT_BYTES
            || pid == 0
            || creation_filetime == 0
            || !(7..=350).contains(&path_units)
        {
            return INVALID;
        }
        let (Some(a), Some(b)) = (region(image, path_units as usize), region(output, 1)) else {
            return INVALID;
        };
        if !disjoint(a, b) {
            return INVALID;
        }
        // SAFETY: the documented caller contract supplies this initialized and bounded input.
        let image = unsafe { std::slice::from_raw_parts(image, path_units as usize) };
        if !valid_image(image) {
            return INVALID;
        }
        let observed = match observe(pid, creation_filetime, image) {
            Ok(observed) => observed,
            Err(status) => return status,
        };
        // SAFETY: the caller has reserved an aligned exclusive output disjoint from the input.
        unsafe { output.write(observed) };
        OK
    })
}

#[cfg(not(windows))]
fn observe(_: u32, _: u64, _: &[u16]) -> Result<GameProcessObservationV1, i32> {
    Err(UNSUPPORTED)
}

#[cfg(windows)]
fn observe(pid: u32, created: u64, image: &[u16]) -> Result<GameProcessObservationV1, i32> {
    windows::query(pid, created, image).ok_or(UNAVAILABLE)
}

// Keep all Win32 unsafe boundaries inside one query-only adapter. No process enumeration,
// network operation, path open, debug privilege, policy write or priority change.
#[cfg(windows)]
mod windows {
    use super::{GameProcessObservationV1, RESULT_BYTES};
    use std::{ffi::c_void, ptr};

    type Handle = *mut c_void;
    #[repr(C)]
    #[derive(Default)]
    struct FileTime {
        low: u32,
        high: u32,
    }

    #[link(name = "kernel32")]
    unsafe extern "system" {
        fn OpenProcess(access: u32, inherit: i32, pid: u32) -> Handle;
        fn GetCurrentProcess() -> Handle;
        fn GetCurrentProcessId() -> u32;
        fn GetProcessId(handle: Handle) -> u32;
        fn ProcessIdToSessionId(pid: u32, session: *mut u32) -> i32;
        fn WaitForSingleObject(handle: Handle, milliseconds: u32) -> u32;
        fn GetProcessTimes(
            handle: Handle,
            creation: *mut FileTime,
            exit: *mut FileTime,
            kernel: *mut FileTime,
            user: *mut FileTime,
        ) -> i32;
        fn QueryFullProcessImageNameW(
            handle: Handle,
            flags: u32,
            buffer: *mut u16,
            length: *mut u32,
        ) -> i32;
        fn GetPriorityClass(handle: Handle) -> u32;
        fn CompareStringOrdinal(
            a: *const u16,
            a_len: i32,
            b: *const u16,
            b_len: i32,
            ignore_case: i32,
        ) -> i32;
        fn CloseHandle(handle: Handle) -> i32;
    }

    #[link(name = "advapi32")]
    unsafe extern "system" {
        fn OpenProcessToken(process: Handle, access: u32, token: *mut Handle) -> i32;
        fn GetTokenInformation(
            token: Handle,
            info_class: u32,
            out: *mut c_void,
            len: u32,
            needed: *mut u32,
        ) -> i32;
        fn EqualSid(a: *const c_void, b: *const c_void) -> i32;
    }

    struct OwnedHandle(Handle);

    impl Drop for OwnedHandle {
        fn drop(&mut self) {
            // SAFETY: only non-null real handles created by OpenProcess/OpenProcessToken enter this type.
            unsafe { CloseHandle(self.0) };
        }
    }

    fn session(pid: u32) -> Option<u32> {
        let mut session = 0;
        // SAFETY: Win32 writes a single DWORD to this aligned local scalar.
        let ok = unsafe { ProcessIdToSessionId(pid, &mut session) };
        (ok != 0 && session != 0).then_some(session)
    }

    fn user_token(process: Handle) -> Option<OwnedHandle> {
        let mut token = ptr::null_mut();
        // SAFETY: caller passes a live process handle (or the documented current-process
        // pseudo handle), and token points to exclusive local storage for an output handle.
        let ok = unsafe { OpenProcessToken(process, 8, &mut token) }; // TOKEN_QUERY only
        (ok != 0 && !token.is_null()).then(|| OwnedHandle(token))
    }

    const TOKEN_WORDS: usize = 32;

    fn read_user(token: &OwnedHandle, buffer: &mut [usize; TOKEN_WORDS]) -> Option<*const c_void> {
        let mut written = 0;
        let capacity = std::mem::size_of_val(buffer) as u32;
        // SAFETY: token remains live, the pointer-sized array is aligned and exclusive
        // for its full byte capacity, and written names one separate writable DWORD.
        if unsafe {
            GetTokenInformation(
                token.0,
                1,
                buffer.as_mut_ptr().cast(),
                capacity,
                &mut written,
            )
        } == 0
            || written <= std::mem::size_of::<usize>() as u32
            || written > capacity
        {
            return None;
        }
        // SAFETY: TOKEN_USER begins with the SID_AND_ATTRIBUTES Sid pointer. Its representation
        // was produced by the OS in this successful, aligned TOKEN_USER buffer.
        let sid = unsafe { buffer.as_ptr().cast::<*const c_void>().read() };
        let offset = sid.addr().checked_sub(buffer.as_ptr().addr())?;
        let header_end = offset.checked_add(8)?;
        if header_end > written as usize {
            return None;
        }
        // SAFETY: the checked eight-byte SID header is inside the initialized TOKEN_USER buffer.
        let sub_authorities =
            unsafe { buffer.as_ptr().cast::<u8>().add(offset + 1).read() } as usize;
        let end = header_end.checked_add(sub_authorities.checked_mul(4)?)?;
        (sub_authorities <= 15 && end <= written as usize).then_some(sid)
    }

    fn same_user(target: &OwnedHandle) -> Option<bool> {
        let target = user_token(target.0)?;
        // SAFETY: no preconditions on the current-process pseudo handle getter.
        let current = user_token(unsafe { GetCurrentProcess() })?;
        let mut own_buffer = [0usize; TOKEN_WORDS];
        let mut target_buffer = [0usize; TOKEN_WORDS];
        let a = read_user(&current, &mut own_buffer)?;
        let b = read_user(&target, &mut target_buffer)?;
        // SAFETY: each pointer names an in-bounds Win32 SID in its own validated,
        // initialized TOKEN_USER buffer, which is not moved or modified during this call.
        let matches = unsafe { EqualSid(a, b) } != 0;
        Some(matches)
    }

    pub(super) fn query(
        pid: u32,
        expected: u64,
        image: &[u16],
    ) -> Option<GameProcessObservationV1> {
        // SAFETY: scalar inputs; OpenProcess returns a new handle or NULL. Request only
        // PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE with noninheritable handle.
        let ptr = unsafe { OpenProcess(0x0010_1000, 0, pid) };
        if ptr.is_null() {
            return None;
        }
        let process = OwnedHandle(ptr);
        let mut creation = FileTime::default();
        let mut exit = FileTime::default();
        let mut kernel = FileTime::default();
        let mut user = FileTime::default();
        // SAFETY: process is pinned and the four local FILETIMEs are distinct writable outputs.
        let has_times =
            unsafe { GetProcessTimes(process.0, &mut creation, &mut exit, &mut kernel, &mut user) }
                != 0;
        let born = (u64::from(creation.high) << 32) | u64::from(creation.low);
        // SAFETY: process stays live as a Win32 object even after target exit; these queries do not modify it.
        if !has_times
            || born != expected
            || unsafe { GetProcessId(process.0) } != pid
            || unsafe { WaitForSingleObject(process.0, 0) } != 258
        {
            return None;
        }
        // SAFETY: no preconditions on GetCurrentProcessId.
        let mine = session(unsafe { GetCurrentProcessId() })?;
        if session(pid)? != mine || !same_user(&process)? {
            return None;
        }
        let mut observed = [0u16; 1024];
        let mut n = observed.len() as u32;
        // SAFETY: output data is a bounded initialized UTF-16 array and length an independent in/out DWORD.
        if unsafe { QueryFullProcessImageNameW(process.0, 0, observed.as_mut_ptr(), &mut n) } == 0
            || n == 0
            || n >= observed.len() as u32
        {
            return None;
        }
        // SAFETY: each array covers its explicit code-unit count, which is bounded below i32::MAX.
        if unsafe {
            CompareStringOrdinal(
                observed.as_ptr(),
                n as i32,
                image.as_ptr(),
                image.len() as i32,
                1,
            )
        } != 2
        {
            return None;
        }
        // SAFETY: the same query-only process handle is open for both calls.
        let priority = unsafe { GetPriorityClass(process.0) };
        if !matches!(priority, 0x20 | 0x40 | 0x80 | 0x100 | 0x4000 | 0x8000)
            || unsafe { WaitForSingleObject(process.0, 0) } != 258
        {
            return None;
        }
        let ticks = |value: FileTime| (u64::from(value.high) << 32) | u64::from(value.low);
        let cpu_time_100ns = ticks(kernel).checked_add(ticks(user))?;
        Some(GameProcessObservationV1 {
            size: RESULT_BYTES,
            pid,
            session: mine,
            priority,
            creation_filetime: born,
            cpu_time_100ns,
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn rejects_invalid_request_without_writing_observation() {
        let path: Vec<_> = "C:\\Games\\game.exe".encode_utf16().collect();
        let nonscoped: Vec<_> = "D:relative.exe".encode_utf16().collect();
        let canary = GameProcessObservationV1 {
            size: 96,
            pid: 3,
            session: 2,
            priority: 11,
            creation_filetime: 13,
            cpu_time_100ns: 19,
        };
        let mut out = canary;
        for (pid, born, p, len, output_len) in [
            (0, 1, path.as_ptr(), path.len() as u32, RESULT_BYTES),
            (1, 0, path.as_ptr(), path.len() as u32, RESULT_BYTES),
            (1, 1, path.as_ptr(), u32::MAX, RESULT_BYTES),
            (1, 1, path.as_ptr(), path.len() as u32, 0),
            (1, 1, std::ptr::null(), path.len() as u32, RESULT_BYTES),
            (
                1,
                1,
                nonscoped.as_ptr(),
                nonscoped.len() as u32,
                RESULT_BYTES,
            ),
        ] {
            // SAFETY: the owned buffers are live and nonoverlapping for all valid sizes.
            // Incorrect scalar/null/length combinations are rejected before use.
            let status =
                unsafe { nexora_observe_game_process_v1(pid, born, p, len, &mut out, output_len) };
            assert_eq!(status, INVALID);
            assert_eq!(out, canary);
        }
        #[cfg(not(windows))]
        {
            // SAFETY: valid owned input and output buffers; platform unavailable.
            let status = unsafe {
                nexora_observe_game_process_v1(
                    1,
                    1,
                    path.as_ptr(),
                    path.len() as u32,
                    &mut out,
                    RESULT_BYTES,
                )
            };
            assert_eq!(status, UNSUPPORTED);
            assert_eq!(out, canary);
        }
    }
}
