"""Lightweight zero-dependency local MCP stdio server for SilkConnect AI debugging."""

import json
from pathlib import Path
import shutil
import subprocess
import sys


REPO_ROOT = Path(__file__).resolve().parent.parent
SILK_DEBUG_PS1 = REPO_ROOT / "scripts" / "SilkDebug.ps1"
SERVER_INFO = {"name": "silkconnect-debug", "version": "0.2.0"}
PROTOCOL_VERSION = "2024-11-05"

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
        "description": "Ensure two hidden, muted isolated game clients matching the current Release DLL SHA-256 are running and ready with loopback HTTP RPC.",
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
    return shutil.which("pwsh") or shutil.which("powershell") or "powershell.exe"


def _run_silk_debug(ps_args: list[str], timeout: int = 300) -> tuple[int, str, str]:
    cmd = [_shell_executable(), "-NoProfile", "-File", str(SILK_DEBUG_PS1), *ps_args]
    proc = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=timeout)
    return proc.returncode, proc.stdout.strip(), proc.stderr.strip()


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
        return {
            "jsonrpc": "2.0",
            "id": req_id,
            "result": {
                "protocolVersion": PROTOCOL_VERSION,
                "capabilities": {"tools": {}},
                "serverInfo": SERVER_INFO,
            },
        }
    if method == "ping":
        return {"jsonrpc": "2.0", "id": req_id, "result": {}}
    if method == "tools/list":
        return {"jsonrpc": "2.0", "id": req_id, "result": {"tools": TOOLS}}
    if method == "tools/call":
        params = message.get("params") or {}
        tool_name = params.get("name", "")
        tool_args = params.get("arguments") or {}
        is_error, content = _dispatch_tool(tool_name, tool_args)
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
