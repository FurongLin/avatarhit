"""Read-only Windows Restart Manager query. Does not shut down or restart processes."""
from pathlib import Path
import ctypes
from ctypes import wintypes
import json

work = Path(__file__).resolve().parent
target = work.parents[1] / 'ExperimentData/P01_20261110_164626_859_commands.csv'

class UniqueProcess(ctypes.Structure):
    _fields_ = [('pid', wintypes.DWORD), ('started', wintypes.FILETIME)]

class ProcessInfo(ctypes.Structure):
    _fields_ = [('process', UniqueProcess),
                ('app_name', wintypes.WCHAR * 256),
                ('service_name', wintypes.WCHAR * 64),
                ('app_type', ctypes.c_int), ('app_status', wintypes.ULONG),
                ('terminal_session_id', wintypes.DWORD), ('restartable', wintypes.BOOL)]

rm = ctypes.WinDLL('Rstrtmgr.dll')
rm.RmStartSession.argtypes = [ctypes.POINTER(wintypes.DWORD), wintypes.DWORD, wintypes.LPWSTR]
rm.RmStartSession.restype = wintypes.DWORD
rm.RmRegisterResources.argtypes = [wintypes.DWORD, wintypes.UINT, ctypes.POINTER(wintypes.LPCWSTR),
    wintypes.UINT, ctypes.POINTER(UniqueProcess), wintypes.UINT, ctypes.POINTER(wintypes.LPCWSTR)]
rm.RmRegisterResources.restype = wintypes.DWORD
rm.RmGetList.argtypes = [wintypes.DWORD, ctypes.POINTER(wintypes.UINT), ctypes.POINTER(wintypes.UINT),
    ctypes.POINTER(ProcessInfo), ctypes.POINTER(wintypes.DWORD)]
rm.RmGetList.restype = wintypes.DWORD
rm.RmEndSession.argtypes = [wintypes.DWORD]
rm.RmEndSession.restype = wintypes.DWORD

session = wintypes.DWORD()
key = ctypes.create_unicode_buffer(33)
code = rm.RmStartSession(ctypes.byref(session), 0, key)
if code:
    raise ctypes.WinError(code)
try:
    resources = (wintypes.LPCWSTR * 1)(str(target))
    code = rm.RmRegisterResources(session, 1, resources, 0, None, 0, None)
    if code:
        raise ctypes.WinError(code)
    needed, count, reasons = wintypes.UINT(), wintypes.UINT(), wintypes.DWORD()
    code = rm.RmGetList(session, ctypes.byref(needed), ctypes.byref(count), None, ctypes.byref(reasons))
    if code not in (0, 234):
        raise ctypes.WinError(code)
    items = []
    if needed.value:
        for attempt in range(3):
            count.value = needed.value
            entries = (ProcessInfo * count.value)()
            code = rm.RmGetList(session, ctypes.byref(needed), ctypes.byref(count), entries, ctypes.byref(reasons))
            if code == 234:
                continue
            if code:
                raise ctypes.WinError(code)
            for entry in entries[:count.value]:
                items.append({'pid': entry.process.pid, 'application_name': entry.app_name,
                    'service_name': entry.service_name, 'application_type': entry.app_type,
                    'application_status': entry.app_status,
                    'terminal_session_id': entry.terminal_session_id,
                    'restartable': bool(entry.restartable)})
            break
        else:
            raise RuntimeError('Process list kept changing during Restart Manager query.')
    report = {'target': str(target), 'query': 'Windows Restart Manager, read-only', 'processes': items,
              'actions_taken': 'None: no process or handle was closed; no restart/shutdown requested.'}
    (work / 'file-locks.json').write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf-8')
    print(json.dumps(report, ensure_ascii=False, indent=2))
finally:
    rm.RmEndSession(session)
