//! Pages of results that the connected desktop user can actually access.

use crate::security::{SearchClientToken, mandatory_rid};
use fmf_core::engine::{EngineError, ResultSet, Row};
use fmf_core::wtf8::wtf8_to_utf16;
use fmf_proto::messages;
use std::os::windows::io::{AsRawHandle, FromRawHandle, OwnedHandle};
use std::sync::atomic::{AtomicBool, Ordering};
use windows_sys::Wdk::Foundation::OBJECT_ATTRIBUTES;
use windows_sys::Wdk::Storage::FileSystem::{
    FILE_OPEN, FILE_OPEN_REPARSE_POINT, FILE_SYNCHRONOUS_IO_NONALERT, NtCreateFile,
};
use windows_sys::Win32::Foundation::{
    HANDLE, INVALID_HANDLE_VALUE, LocalFree, OBJ_CASE_INSENSITIVE, OBJ_DONT_REPARSE, UNICODE_STRING,
};
use windows_sys::Win32::Security::Authorization::{GetSecurityInfo, SE_FILE_OBJECT};
use windows_sys::Win32::Security::{
    ACE_HEADER, ACL, ATTRIBUTE_SECURITY_INFORMATION, AccessCheck, DACL_SECURITY_INFORMATION,
    GENERIC_MAPPING, GROUP_SECURITY_INFORMATION, GetAce, GetSecurityDescriptorDacl,
    GetSecurityDescriptorSacl, LABEL_SECURITY_INFORMATION, OWNER_SECURITY_INFORMATION,
    PRIVILEGE_SET, SCOPE_SECURITY_INFORMATION, SYSTEM_MANDATORY_LABEL_ACE,
};
use windows_sys::Win32::Storage::FileSystem::{
    BY_HANDLE_FILE_INFORMATION, CreateFileW, FILE_ALL_ACCESS, FILE_ATTRIBUTE_DIRECTORY,
    FILE_ATTRIBUTE_REPARSE_POINT, FILE_FLAG_BACKUP_SEMANTICS, FILE_FLAG_OPEN_REPARSE_POINT,
    FILE_GENERIC_EXECUTE, FILE_GENERIC_READ, FILE_GENERIC_WRITE, FILE_LIST_DIRECTORY,
    FILE_READ_ATTRIBUTES, FILE_SHARE_DELETE, FILE_SHARE_READ, FILE_SHARE_WRITE, GetDriveTypeW,
    GetFileInformationByHandle, OPEN_EXISTING, READ_CONTROL, SYNCHRONIZE,
};
use windows_sys::Win32::System::IO::IO_STATUS_BLOCK;
use windows_sys::Win32::System::SystemServices::SYSTEM_MANDATORY_LABEL_NO_READ_UP;

#[derive(Default)]
pub(crate) struct VisibleCursor {
    raw: usize,
    visible: u64,
}

impl VisibleCursor {
    pub(crate) fn page(
        &mut self,
        set: &ResultSet,
        offset: u64,
        count: usize,
        disconnected: &AtomicBool,
        token: &SearchClientToken,
    ) -> Result<Vec<u8>, EngineError> {
        if offset != self.visible {
            return Err(EngineError::Stale);
        }
        let mut raw = self.raw;
        let mut rows = Vec::new();
        let mut blob = Vec::new();
        let mut more = false;
        let mut volumes = std::array::from_fn::<_, 26, _>(|_| None);
        'scan: while raw < set.len() {
            if disconnected.load(Ordering::Acquire) {
                return Err(EngineError::Cancelled);
            }
            for mut row in set.page(raw, 64)? {
                if is_visible(&mut row, token, &mut volumes) {
                    if rows.len() == count {
                        more = true;
                        break 'scan;
                    }
                    let name_off = blob.len() as u32;
                    blob.extend_from_slice(&row.name);
                    let parent_path_off = blob.len() as u32;
                    blob.extend_from_slice(&row.parent_path);
                    rows.push(messages::FmfRow {
                        entry_ref: 0,
                        frn: 0,
                        size: row.size,
                        mtime: row.mtime,
                        name_off,
                        parent_path_off,
                        flags: row.flags,
                        name_len: row.name.len() as u32,
                        parent_path_len: row.parent_path.len() as u32,
                        _reserved: 0,
                    });
                }
                raw += 1;
            }
        }
        if !set.is_current() {
            return Err(EngineError::Stale);
        }
        let page = messages::encode_page(&rows, &blob)
            .map_err(|_| EngineError::PageEncoding("could not encode the visible page"))?;
        let mut reply = Vec::with_capacity(4 + page.len());
        reply.extend_from_slice(&u32::from(more).to_le_bytes());
        reply.extend_from_slice(&page);
        self.raw = raw;
        self.visible += rows.len() as u64;
        Ok(reply)
    }
}

fn is_visible(
    row: &mut Row,
    token: &SearchClientToken,
    volumes: &mut [Option<OwnedHandle>; 26],
) -> bool {
    let mut path = Vec::new();
    wtf8_to_utf16(&row.parent_path, &mut path);
    if path.len() < 3 || !matches!(path[0], 65..=90 | 97..=122) || path[1..3] != [58, 92] {
        return false;
    }
    let relative = &path[3..];
    let relative = relative.strip_suffix(&[92]).unwrap_or(relative);
    if !relative.is_empty()
        && relative
            .split(|&unit| unit == 92)
            .any(|name| !valid_component(name))
    {
        return false;
    }
    let letter = (path[0] as u8).to_ascii_uppercase();
    let root = &mut volumes[usize::from(letter - b'A')];
    if root.is_none() {
        *root = open_root(letter);
    }
    let Some(root) = root.as_ref() else {
        return false;
    };
    let directory;
    let parent = if relative.is_empty() {
        root
    } else {
        let Some(opened) = open_relative(root, relative) else {
            return false;
        };
        directory = opened;
        &directory
    };
    let Some(parent_info) = information(parent) else {
        return false;
    };
    if parent_info.dwFileAttributes & (FILE_ATTRIBUTE_DIRECTORY | FILE_ATTRIBUTE_REPARSE_POINT)
        != FILE_ATTRIBUTE_DIRECTORY
        || !allows_access(parent.as_raw_handle().cast(), token, FILE_LIST_DIRECTORY)
    {
        return false;
    }
    let mut name = Vec::new();
    wtf8_to_utf16(&row.name, &mut name);
    if !valid_component(&name) {
        return false;
    }
    let Some(file) = open_relative(parent, &name) else {
        return false;
    };
    if !allows_access(file.as_raw_handle().cast(), token, FILE_READ_ATTRIBUTES) {
        return false;
    }
    let Some(info) = information(&file) else {
        return false;
    };
    let file_id = (u64::from(info.nFileIndexHigh) << 32) | u64::from(info.nFileIndexLow);
    let is_directory = info.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY != 0;
    if file_id != row.frn
        || info.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT != 0
        || is_directory != (row.flags & messages::row_flags::DIRECTORY != 0)
    {
        return false;
    }
    // Read current metadata only after validating the DACL on the same handle.
    row.size = (u64::from(info.nFileSizeHigh) << 32) | u64::from(info.nFileSizeLow);
    row.mtime = (i64::from(info.ftLastWriteTime.dwHighDateTime) << 32)
        | i64::from(info.ftLastWriteTime.dwLowDateTime);
    true
}

const SHARE: u32 = FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE;
const QUERY_ACCESS: u32 = FILE_READ_ATTRIBUTES | READ_CONTROL;

fn valid_component(name: &[u16]) -> bool {
    !name.is_empty()
        && name != [46]
        && name != [46, 46]
        && !name.iter().any(|c| matches!(c, 0 | 47 | 58 | 92))
}

fn open_root(letter: u8) -> Option<OwnedHandle> {
    let root = [u16::from(letter), 58, 92, 0];
    const DRIVE_FIXED: u32 = 3;
    if unsafe { GetDriveTypeW(root.as_ptr()) } != DRIVE_FIXED {
        return None;
    }
    let extended = [92, 92, 63, 92, root[0], 58, 92, 0];
    let handle = unsafe {
        CreateFileW(
            extended.as_ptr(),
            QUERY_ACCESS,
            SHARE,
            std::ptr::null(),
            OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT,
            std::ptr::null_mut(),
        )
    };
    (handle != INVALID_HANDLE_VALUE).then(|| unsafe { OwnedHandle::from_raw_handle(handle.cast()) })
}

fn open_relative(parent: &OwnedHandle, name: &[u16]) -> Option<OwnedHandle> {
    // Resolve under an already-open local volume/parent and refuse all
    // reparses. A renamed directory or junction cannot redirect a SYSTEM
    // metadata open to a network location or another file tree.
    let bytes = u16::try_from(name.len().checked_mul(2)?).ok()?;
    let name = UNICODE_STRING {
        Length: bytes,
        MaximumLength: bytes,
        Buffer: name.as_ptr().cast_mut(),
    };
    let attrs = OBJECT_ATTRIBUTES {
        Length: size_of::<OBJECT_ATTRIBUTES>() as u32,
        RootDirectory: parent.as_raw_handle().cast(),
        ObjectName: &raw const name,
        Attributes: OBJ_CASE_INSENSITIVE | OBJ_DONT_REPARSE,
        SecurityDescriptor: std::ptr::null(),
        SecurityQualityOfService: std::ptr::null(),
    };
    let mut handle = std::ptr::null_mut();
    let mut io = IO_STATUS_BLOCK::default();
    let status = unsafe {
        NtCreateFile(
            &raw mut handle,
            QUERY_ACCESS | SYNCHRONIZE,
            &raw const attrs,
            &raw mut io,
            std::ptr::null(),
            0,
            SHARE,
            FILE_OPEN,
            FILE_OPEN_REPARSE_POINT | FILE_SYNCHRONOUS_IO_NONALERT,
            std::ptr::null(),
            0,
        )
    };
    (status >= 0 && !handle.is_null())
        .then(|| unsafe { OwnedHandle::from_raw_handle(handle.cast()) })
}

fn information(file: &OwnedHandle) -> Option<BY_HANDLE_FILE_INFORMATION> {
    let mut info = BY_HANDLE_FILE_INFORMATION::default();
    (unsafe { GetFileInformationByHandle(file.as_raw_handle().cast(), &raw mut info) } != 0)
        .then_some(info)
}

fn allows_access(file: HANDLE, token: &SearchClientToken, access: u32) -> bool {
    let mut descriptor = std::ptr::null_mut();
    let status = unsafe {
        GetSecurityInfo(
            file,
            SE_FILE_OBJECT,
            OWNER_SECURITY_INFORMATION
                | GROUP_SECURITY_INFORMATION
                | DACL_SECURITY_INFORMATION
                | LABEL_SECURITY_INFORMATION
                | SCOPE_SECURITY_INFORMATION
                | ATTRIBUTE_SECURITY_INFORMATION,
            std::ptr::null_mut(),
            std::ptr::null_mut(),
            std::ptr::null_mut(),
            std::ptr::null_mut(),
            &raw mut descriptor,
        )
    };
    if status != 0 || descriptor.is_null() {
        return false;
    }
    let result = allows_descriptor(descriptor, token, access);
    unsafe { LocalFree(descriptor.cast()) };
    result
}

fn allows_descriptor(
    descriptor: windows_sys::Win32::Security::PSECURITY_DESCRIPTOR,
    token: &SearchClientToken,
    access: u32,
) -> bool {
    let mut dacl = std::ptr::null_mut();
    let mut sacl = std::ptr::null_mut();
    let mut present = 0;
    let mut defaulted = 0;
    if unsafe {
        GetSecurityDescriptorDacl(
            descriptor,
            &raw mut present,
            &raw mut dacl,
            &raw mut defaulted,
        )
    } == 0
        || unsafe {
            GetSecurityDescriptorSacl(
                descriptor,
                &raw mut present,
                &raw mut sacl,
                &raw mut defaulted,
            )
        } == 0
    {
        return false;
    }
    // This checker handles ordinary NTFS ACLs and mandatory labels. Do not
    // return an object that uses conditional ACEs or a central access policy.
    if !every_ace(dacl, |ace| unsafe { matches!((*ace).AceType, 0 | 1) })
        || !every_ace(sacl, |ace| unsafe {
            const MANDATORY_LABEL: u8 = 0x11;
            if (*ace).AceType != MANDATORY_LABEL
                || ((*ace).AceSize as usize) < size_of::<SYSTEM_MANDATORY_LABEL_ACE>()
            {
                return false;
            }
            let label = ace.cast::<SYSTEM_MANDATORY_LABEL_ACE>();
            let sid = std::ptr::addr_of_mut!((*label).SidStart).cast();
            mandatory_rid(sid).is_some_and(|rid| {
                (*label).Mask & SYSTEM_MANDATORY_LABEL_NO_READ_UP == 0 || token.integrity() >= rid
            })
        })
    {
        return false;
    }
    let mapping = GENERIC_MAPPING {
        GenericRead: FILE_GENERIC_READ,
        GenericWrite: FILE_GENERIC_WRITE,
        GenericExecute: FILE_GENERIC_EXECUTE,
        GenericAll: FILE_ALL_ACCESS,
    };
    let mut privileges = PRIVILEGE_SET::default();
    let mut length = size_of::<PRIVILEGE_SET>() as u32;
    let mut granted = 0;
    let mut allowed = 0;
    let checked = unsafe {
        AccessCheck(
            descriptor,
            token.raw(),
            access,
            &raw const mapping,
            &raw mut privileges,
            &raw mut length,
            &raw mut granted,
            &raw mut allowed,
        )
    };
    checked != 0 && allowed != 0 && granted & access == access
}

fn every_ace(acl: *mut ACL, check: impl Fn(*mut ACE_HEADER) -> bool) -> bool {
    if acl.is_null() {
        return true;
    }
    (0..u32::from(unsafe { (*acl).AceCount })).all(|index| {
        let mut ace = std::ptr::null_mut();
        (unsafe { GetAce(acl, index, &raw mut ace) }) != 0 && !ace.is_null() && check(ace.cast())
    })
}
