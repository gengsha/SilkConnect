"""Lightweight zero-dependency local MCP stdio server for SilkConnect AI debugging."""

import hashlib
import json
from pathlib import Path
import re
import shutil
import subprocess
import sys


REPO_ROOT = Path(__file__).resolve().parent.parent
SCRIPTS_DIR = REPO_ROOT / "scripts"
PROFILES_DIR = REPO_ROOT / "artifacts" / "profiles"
SILK_DEBUG_PS1 = SCRIPTS_DIR / "SilkDebug.ps1"
SERVER_INFO = {"name": "silkconnect-debug", "version": "0.3.0"}
SUPPORTED_PROTOCOL_VERSIONS = ("2024-11-05", "2025-03-26", "2025-06-18")
DEFAULT_PROTOCOL_VERSION = "2024-11-05"
ALLOWED_SCRIPT_RE = re.compile(r"^(Test-[A-Za-z0-9_-]+|Start-Debug|Invoke-DebugWarp|Measure-RoomFrames)\.ps1$")
PROFILE_NAME_RE = re.compile(r"^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$")
SLOT_BY_RUNTIME = {"Host": 1, "Guest": 2, "ThirdClient": 3}

TOOLS = [
    {
        "name": "build_and_rules",
        "description": "Run PowerShell syntax check, build SilkConnect + SilkConnect.TestHarness (with SSMP), and execute RoomRules logic tests.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "configuration": {"type": "string", "enum": ["Release", "Debug"], "default": "Release"},
                "noRules": {"type": "boolean", "default": False},
                "ruleFilter": {"type": "string", "description": "RoomRules group filter; implies an explicitly partial RoomRules run."},
                "ruleSuites": {"type": "array", "items": {"type": "string"}, "description": "Selected suite names; defaults to all discovered suites."},
            },
        },
    },
    {
        "name": "session_ensure",
        "description": "Ensure two visible, default-muted isolated game clients (press F7 when a game window is focused to toggle audio) matching the current Release DLL SHA-256 are running and ready with loopback HTTP RPC.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "hostProfile": {"type": "string", "default": "p22-song04-a"},
                "guestProfile": {"type": "string", "default": "p22-song04-b"},
                "forceRestart": {"type": "boolean", "default": False},
            },
        },
    },
    {
        "name": "session_stop",
        "description": "Gracefully quit running debug profiles and archive their logs.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "hostProfile": {"type": "string", "default": "p22-song04-a"},
                "guestProfile": {"type": "string", "default": "p22-song04-b"},
            },
        },
    },
    {
        "name": "game_rpc",
        "description": "Call a loopback HTTP JSON-RPC method on a running profile (debug.capabilities, scene.query, fsm.act, wait.until, input.route, fault.inject, fault.clear, fault.status, session.reset, screenshot, legacy).",
        "inputSchema": {
            "type": "object",
            "required": ["profile", "method"],
            "properties": {
                "profile": {"type": "string"},
                "method": {"type": "string"},
                "params": {"type": "object", "default": {}},
                "timeout": {"type": "integer", "default": 30},
                "saveBinaryPath": {"type": "string"},
            },
        },
    },
    {
        "name": "run_suite",
        "description": "Run dual-client live regression suite (Room, Flea, Wanderer, Song04) with automatic failure timeline bundling.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "cases": {"type": "array", "items": {"type": "string", "enum": ["Room", "Flea", "Wanderer", "Song04"]}},
                "tags": {"type": "array", "items": {"type": "string", "enum": ["all", "smoke", "room", "progress", "combat"]}},
                "reuseClients": {"type": "boolean", "default": False},
                "keepRunning": {"type": "boolean", "default": False},
                "failFast": {"type": "boolean", "default": False},
                "port": {"type": "integer", "default": 0},
            },
        },
    },
    {
        "name": "static_il_query",
        "description": "Inspect Assembly-CSharp.dll via Mono.Cecil: types/methods, -Callers cross-references, -FieldRefs read/write sites, or ilspycmd decompilation.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "type": {"type": "string"},
                "method": {"type": "string"},
                "callers": {"type": "string"},
                "fieldRefs": {"type": "string"},
                "decompile": {"type": "boolean", "default": False},
                "limit": {"type": "integer", "default": 100},
            },
        },
    },
    {
        "name": "static_scene_query",
        "description": "Inspect or search Silksong scene bundles (typetree, --find-fsm, --find-flag, --find-script, --find-name) or build/query the cross-scene SQLite index.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "scene": {"type": "string"},
                "objectIds": {"type": "array", "items": {"type": "integer"}},
                "typetree": {"type": "boolean", "default": False},
                "findName": {"type": "string"},
                "findScript": {"type": "string"},
                "findFsm": {"type": "string"},
                "findFlag": {"type": "string"},
                "indexPath": {"type": "string"},
                "buildIndex": {"type": "boolean", "default": False},
                "limit": {"type": "integer", "default": 100},
            },
        },
    },
    {
        "name": "run_test_script",
        "description": "Run an allowlisted SilkConnect PowerShell test script (Test-*.ps1, Start-Debug.ps1, Invoke-DebugWarp.ps1, or Measure-RoomFrames.ps1) directly on the host interactive desktop with visible, default-muted windows (press F7 while a game window is focused to toggle audio).",
        "inputSchema": {
            "type": "object",
            "required": ["script"],
            "properties": {
                "script": {
                    "type": "string",
                    "description": "Allowlisted script filename under scripts/, e.g. 'Test-NativeBellBeast.ps1' or 'Test-FastDualClient.ps1'.",
                },
                "arguments": {
                    "type": "array",
                    "items": {"type": "string"},
                    "default": [],
                    "description": "PowerShell argument array passed verbatim to the script, e.g. ['-HostProfile', 'native-bell-a', '-GuestProfile', 'native-bell-b', '-VerifyCombat', '-UsePrebuilt'].",
                },
                "timeout": {
                    "type": "integer",
                    "default": 300,
                    "description": "Execution timeout in seconds (10 to 1800).",
                },
                "restoreSaves": {
                    "type": "boolean",
                    "default": False,
                    "description": "If true, restore each involved profile's latest before-test.dat save after the script finishes and verify SHA-256.",
                },
                "profiles": {
                    "type": "array",
                    "items": {"type": "string"},
                    "description": "Optional profile names to restore when restoreSaves=true; inferred from -Profile/-HostProfile/-GuestProfile arguments if omitted.",
                },
            },
        },
    },
    {
        "name": "restore_test_saves",
        "description": "Restore isolated test saves from each profile's latest run before-test.dat back to the storage path recorded in run.json and verify SHA-256.",
        "inputSchema": {
            "type": "object",
            "required": ["profiles"],
            "properties": {
                "profiles": {
                    "type": "array",
                    "items": {"type": "string"},
                    "description": "Isolated profile names, e.g. ['native-bell-a', 'native-bell-b'].",
                },
                "slots": {
                    "type": "object",
                    "description": "Optional map of profile name -> save slot number (1-4). Defaults to Host=1, Guest=2, ThirdClient=3 from run.json.",
                },
            },
        },
    },
    {
        "name": "profiles_manage",
        "description": "Inspect disk usage of isolated debug profiles or safely clean GameCopies / OldRuns / Full profiles.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "mode": {"type": "string", "enum": ["Status", "GameCopies", "OldRuns", "Full"], "default": "Status"},
                "dryRun": {"type": "boolean", "default": True},
            },
        },
    },
]


def _shell_executable() -> str:
    pwsh = shutil.which("pwsh")
    if pwsh:
        return pwsh
    default_pwsh = Path(r"C:\Program Files\PowerShell\7\pwsh.exe")
    if default_pwsh.is_file():
        return str(default_pwsh)
    return shutil.which("powershell") or "powershell.exe"


def _run_ps_file(script_path: Path, ps_args: list[str], timeout: int = 300) -> tuple[int, str, str]:
    cmd = [_shell_executable(), "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(script_path), *ps_args]
    kwargs: dict = {
        "capture_output": True,
        "text": True,
        "encoding": "utf-8",
        "errors": "replace",
        "cwd": str(REPO_ROOT),
        "timeout": timeout,
    }
    if sys.platform == "win32":
        kwargs["creationflags"] = subprocess.CREATE_NO_WINDOW
    try:
        proc = subprocess.run(cmd, **kwargs)
    except subprocess.TimeoutExpired as exc:
        out = (exc.stdout or "") if isinstance(exc.stdout, str) else ""
        err = (exc.stderr or "") if isinstance(exc.stderr, str) else ""
        return 124, out.strip(), f"Timed out after {timeout}s.\n{err}".strip()
    return proc.returncode, proc.stdout.strip(), proc.stderr.strip()


def _run_silk_debug(ps_args: list[str], timeout: int = 300) -> tuple[int, str, str]:
    return _run_ps_file(SILK_DEBUG_PS1, ps_args, timeout=timeout)


def _sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as fh:
        for chunk in iter(lambda: fh.read(65536), b""):
            h.update(chunk)
    return h.hexdigest().upper()


def _infer_profiles_from_args(ps_args: list[str]) -> list[str]:
    found: list[str] = []
    flags = {"-profile", "-hostprofile", "-guestprofile", "-thirdprofile"}
    for idx, token in enumerate(ps_args[:-1]):
        if token.lower() in flags:
            cand = ps_args[idx + 1]
            if PROFILE_NAME_RE.match(cand) and cand not in found:
                found.append(cand)
    return found


def _restore_profile_saves(profiles: list[str], slot_overrides: dict | None = None) -> tuple[bool, dict]:
    slot_overrides = slot_overrides or {}
    results: list[dict] = []
    had_error = False
    for profile in profiles:
        if not isinstance(profile, str) or not PROFILE_NAME_RE.match(profile):
            had_error = True
            results.append({"profile": str(profile), "status": "error", "error": "Invalid profile name."})
            continue
        runs_root = PROFILES_DIR / profile / "runs"
        if not runs_root.is_dir():
            had_error = True
            results.append({"profile": profile, "status": "error", "error": f"Missing runs directory: {runs_root}"})
            continue
        run_dirs = sorted(
            [p for p in runs_root.iterdir() if p.is_dir() and (p / "run.json").is_file()],
            key=lambda p: p.name,
        )
        if not run_dirs:
            had_error = True
            results.append({"profile": profile, "status": "error", "error": "No recorded run.json found."})
            continue
        latest_run = run_dirs[-1]
        try:
            manifest = json.loads((latest_run / "run.json").read_text(encoding="utf-8-sig"))
        except Exception as exc:
            had_error = True
            results.append({"profile": profile, "status": "error", "error": f"Failed to read run.json: {exc}"})
            continue
        storage = manifest.get("storage")
        if not storage:
            had_error = True
            results.append({"profile": profile, "status": "error", "error": "run.json missing storage path."})
            continue
        slot = slot_overrides.get(profile)
        if slot is None:
            slot = SLOT_BY_RUNTIME.get(manifest.get("runtimeSlot", ""), 1)
        try:
            slot_int = int(slot)
            if slot_int < 1 or slot_int > 4:
                raise ValueError("slot out of range")
        except Exception:
            had_error = True
            results.append({"profile": profile, "status": "error", "error": f"Invalid save slot: {slot}"})
            continue
        backups = sorted(latest_run.rglob("before-test.dat"), key=lambda p: p.stat().st_mtime)
        if not backups:
            results.append({"profile": profile, "status": "skipped", "reason": "no before-test.dat in latest run", "runDir": str(latest_run)})
            continue
        backup = backups[-1]
        dest = Path(storage) / "default" / f"user{slot_int}.dat"
        try:
            dest.parent.mkdir(parents=True, exist_ok=True)
            expected_hash = _sha256_file(backup)
            shutil.copy2(backup, dest)
            actual_hash = _sha256_file(dest)
            if actual_hash != expected_hash:
                raise RuntimeError(f"SHA-256 mismatch after restore: {actual_hash} != {expected_hash}")
            results.append({
                "profile": profile,
                "status": "restored",
                "slot": slot_int,
                "backup": str(backup),
                "destination": str(dest),
                "sha256": actual_hash,
            })
        except Exception as exc:
            had_error = True
            results.append({"profile": profile, "status": "error", "error": str(exc)})
    return had_error, {"status": "error" if had_error else "ok", "results": results}


def _dispatch_tool(name: str, args: dict) -> tuple[bool, str]:
    ps_args: list[str] = []
    if name == "build_and_rules":
        ps_args = ["build", "-Configuration", args.get("configuration", "Release")]
        if args.get("noRules"):
            ps_args.append("-NoRules")
        if args.get("ruleFilter"):
            ps_args += ["-RuleFilter", str(args["ruleFilter"])]
        if args.get("ruleSuites"):
            ps_args += ["-RuleSuite", ",".join(args["ruleSuites"])]
    elif name == "session_ensure":
        ps_args = ["session-up", "-HostProfile", args.get("hostProfile", "p22-song04-a"),
                   "-GuestProfile", args.get("guestProfile", "p22-song04-b")]
        if args.get("forceRestart"):
            ps_args.append("-ForceRestart")
    elif name == "session_stop":
        ps_args = ["session-down", "-HostProfile", args.get("hostProfile", "p22-song04-a"),
                   "-GuestProfile", args.get("guestProfile", "p22-song04-b")]
    elif name == "game_rpc":
        ps_args = ["rpc", "-Profile", str(args["profile"]), "-Method", str(args["method"]),
                   "-Timeout", str(args.get("timeout", 30))]
        if "params" in args and args["params"] is not None:
            ps_args += ["-ParamsJson", json.dumps(args["params"], ensure_ascii=False)]
        if args.get("saveBinaryPath"):
            ps_args += ["-SaveBinaryPath", str(args["saveBinaryPath"])]
    elif name == "run_suite":
        ps_args = ["suite", "-Port", str(args.get("port", 0))]
        if args.get("cases"):
            ps_args += ["-Case", ",".join(args["cases"])]
        if args.get("tags"):
            ps_args += ["-Tag", ",".join(args["tags"])]
        if args.get("reuseClients"):
            ps_args.append("-ReuseClients")
        if args.get("keepRunning"):
            ps_args.append("-KeepRunning")
        if args.get("failFast"):
            ps_args.append("-FailFast")
    elif name == "static_il_query":
        ps_args = ["static-il", "-Limit", str(args.get("limit", 100))]
        if args.get("callers"):
            ps_args += ["-Callers", str(args["callers"])]
        elif args.get("fieldRefs"):
            ps_args += ["-FieldRefs", str(args["fieldRefs"])]
        else:
            if args.get("type"):
                ps_args += ["-Type", str(args["type"])]
            if args.get("method"):
                ps_args += ["-IlMethod", str(args["method"])]
            if args.get("decompile"):
                ps_args.append("-Decompile")
    elif name == "static_scene_query":
        ps_args = ["static-scene", "-Limit", str(args.get("limit", 100))]
        if args.get("scene"):
            ps_args += ["-Scene", str(args["scene"])]
        for oid in args.get("objectIds", []) or []:
            ps_args += ["-ObjectId", str(oid)]
        if args.get("typetree"):
            ps_args.append("-TypeTree")
        if args.get("findName"):
            ps_args += ["-FindName", str(args["findName"])]
        if args.get("findScript"):
            ps_args += ["-FindScript", str(args["findScript"])]
        if args.get("findFsm"):
            ps_args += ["-FindFsm", str(args["findFsm"])]
        if args.get("findFlag"):
            ps_args += ["-FindFlag", str(args["findFlag"])]
        if args.get("indexPath"):
            ps_args += ["-IndexPath", str(args["indexPath"])]
        if args.get("buildIndex"):
            ps_args.append("-BuildIndex")
    elif name == "run_test_script":
        script_name = str(args.get("script") or "").strip()
        if not ALLOWED_SCRIPT_RE.match(script_name):
            return True, json.dumps({"error": f"Script '{script_name}' is not in the allowlist (Test-*.ps1, Start-Debug.ps1, Invoke-DebugWarp.ps1, Measure-RoomFrames.ps1)."})
        script_path = (SCRIPTS_DIR / script_name).resolve()
        if script_path.parent != SCRIPTS_DIR.resolve() or not script_path.is_file():
            return True, json.dumps({"error": f"Script not found under scripts/: {script_name}"})
        raw_args = args.get("arguments") or []
        if not isinstance(raw_args, list) or not all(isinstance(a, str) for a in raw_args):
            return True, json.dumps({"error": "'arguments' must be an array of strings."})
        try:
            timeout = max(10, min(1800, int(args.get("timeout", 300))))
        except Exception:
            timeout = 300
        code, stdout, stderr = _run_ps_file(script_path, raw_args, timeout=timeout)
        restore_report = None
        restore_err = False
        if args.get("restoreSaves"):
            profiles = args.get("profiles") or _infer_profiles_from_args(raw_args)
            if profiles:
                restore_err, restore_report = _restore_profile_saves(list(profiles))
        payload: dict = {
            "status": "passed" if (code == 0 and not restore_err) else "failed",
            "script": script_name,
            "exitCode": code,
            "stdout": stdout,
        }
        if stderr:
            payload["stderr"] = stderr
        if restore_report is not None:
            payload["restore"] = restore_report
        return (code != 0 or restore_err), json.dumps(payload, ensure_ascii=False)
    elif name == "restore_test_saves":
        profiles = args.get("profiles") or []
        if not isinstance(profiles, list) or not profiles:
            return True, json.dumps({"error": "'profiles' must be a non-empty array of profile names."})
        slots = args.get("slots") if isinstance(args.get("slots"), dict) else None
        had_err, report = _restore_profile_saves(profiles, slots)
        return had_err, json.dumps(report, ensure_ascii=False)
    elif name == "profiles_manage":
        ps_args = ["profiles", "-CleanMode", args.get("mode", "Status")]
        if args.get("dryRun", True):
            ps_args.append("-DryRun")
    else:
        return True, json.dumps({"error": f"Unknown tool: {name}"})

    code, stdout, stderr = _run_silk_debug(ps_args, timeout=600 if name == "run_suite" else 180)
    text = stdout if stdout else stderr
    if code != 0 and stderr and stderr not in text:
        text = f"{text}\n{stderr}".strip()
    return (code != 0), text


def _write_message(payload: dict) -> None:
    sys.stdout.write(json.dumps(payload, ensure_ascii=False) + "\n")
    sys.stdout.flush()


def handle_request(message: dict) -> dict | None:
    method = message.get("method")
    req_id = message.get("id")
    if method == "notifications/initialized":
        return None
    if method == "initialize":
        client_ver = (message.get("params") or {}).get("protocolVersion")
        negotiated = client_ver if client_ver in SUPPORTED_PROTOCOL_VERSIONS else DEFAULT_PROTOCOL_VERSION
        return {
            "jsonrpc": "2.0",
            "id": req_id,
            "result": {
                "protocolVersion": negotiated,
                "capabilities": {"tools": {}},
                "serverInfo": SERVER_INFO,
            },
        }
    if method == "ping":
        return {"jsonrpc": "2.0", "id": req_id, "result": {}}
    if method == "tools/list":
        return {"jsonrpc": "2.0", "id": req_id, "result": {"tools": TOOLS}}
    if method == "resources/list":
        return {"jsonrpc": "2.0", "id": req_id, "result": {"resources": []}}
    if method == "prompts/list":
        return {"jsonrpc": "2.0", "id": req_id, "result": {"prompts": []}}
    if method == "tools/call":
        params = message.get("params") or {}
        tool_name = params.get("name", "")
        tool_args = params.get("arguments") or {}
        try:
            is_error, content = _dispatch_tool(tool_name, tool_args)
        except Exception as exc:
            is_error, content = True, json.dumps({"error": f"{type(exc).__name__}: {exc}"}, ensure_ascii=False)
        return {
            "jsonrpc": "2.0",
            "id": req_id,
            "result": {
                "isError": is_error,
                "content": [{"type": "text", "text": content}],
            },
        }
    if req_id is None:
        return None
    return {
        "jsonrpc": "2.0",
        "id": req_id,
        "error": {"code": -32601, "message": f"Method not found: {method}"},
    }


def main() -> None:
    sys.stdin.reconfigure(encoding="utf-8")
    sys.stdout.reconfigure(encoding="utf-8")
    for raw_line in sys.stdin:
        line = raw_line.strip()
        if not line:
            continue
        try:
            msg = json.loads(line)
        except json.JSONDecodeError as exc:
            _write_message({"jsonrpc": "2.0", "id": None, "error": {"code": -32700, "message": str(exc)}})
            continue
        reply = handle_request(msg)
        if reply is not None:
            _write_message(reply)


if __name__ == "__main__":
    main()
