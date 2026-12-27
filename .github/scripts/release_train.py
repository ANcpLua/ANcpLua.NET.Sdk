#!/usr/bin/env python3
"""Renovate Control Tower helper for ANcpLua first-party releases.

Stdlib-only Python 3. Never modifies repository code or merges pull requests:
it waits for NuGet indexing, ticks Mend Renovate's Dependency Dashboard
'manual job' checkbox via Issues write permission, and renders a read-only
scorecard to GITHUB_STEP_SUMMARY using Pull requests, Actions, and Commit
statuses read permissions.
"""

from __future__ import annotations

import argparse
import base64
import datetime as dt
import gzip
import json
import os
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
from typing import Any

MANUAL_JOB_UNCHECKED = "- [ ] <!-- manual job -->"
MANUAL_JOB_CHECKED = "- [x] <!-- manual job -->"
RENOVATE_BRANCHES = ("renovate/ancplua-sdk", "renovate/major-ancplua-sdk")
SDK_PACKAGE = "ANcpLua.NET.Sdk"
# Validation and indexing took 9 minutes for SDK 7.0.2, 46 for Ward 1.0.3 and 34 for SDK 7.0.5 (2026-12-27).
NUGET_TIMEOUT_S = 5400
FAILED_CONCLUSIONS = {"failure", "timed_out", "action_required", "startup_failure"}
SUCCESS_CONCLUSIONS = {"success", "neutral", "skipped"}


def utc_now_iso() -> str:
    return dt.datetime.now(dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def parse_iso(value: str | None) -> float:
    if not value:
        return 0.0
    try:
        return dt.datetime.fromisoformat(value.replace("Z", "+00:00")).timestamp()
    except ValueError:
        return 0.0


def append_summary(markdown: str) -> None:
    summary_path = os.environ.get("GITHUB_STEP_SUMMARY")
    if summary_path:
        with open(summary_path, "a", encoding="utf-8") as fh:
            fh.write(markdown.rstrip() + "\n\n")
    print(markdown)


def write_github_output(values: dict[str, str]) -> None:
    out_path = os.environ.get("GITHUB_OUTPUT")
    if not out_path:
        return
    with open(out_path, "a", encoding="utf-8") as fh:
        for k, v in values.items():
            fh.write(f"{k}={v}\n")


def http_json(
    url: str,
    *,
    method: str = "GET",
    headers: dict[str, str] | None = None,
    body: dict[str, Any] | None = None,
    timeout: int = 30,
) -> tuple[int, Any]:
    req_headers = {"User-Agent": "ancplua-release-train", "Accept-Encoding": "gzip"}
    if headers:
        req_headers.update(headers)
    data = None
    if body is not None:
        data = json.dumps(body).encode("utf-8")
        req_headers["Content-Type"] = "application/json"
    req = urllib.request.Request(url, data=data, headers=req_headers, method=method)
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            raw = resp.read()
            if resp.headers.get("Content-Encoding") == "gzip" or raw[:2] == b"\x1f\x8b":
                raw = gzip.decompress(raw)
            text = raw.decode("utf-8", errors="replace")
            return resp.status, json.loads(text) if text.strip() else None
    except urllib.error.HTTPError as err:
        raw = err.read()
        if raw[:2] == b"\x1f\x8b":
            try:
                raw = gzip.decompress(raw)
            except OSError:
                pass
        text = raw.decode("utf-8", errors="replace")
        try:
            payload = json.loads(text) if text.strip() else None
        except json.JSONDecodeError:
            payload = {"message": text[:300]}
        return err.code, payload


class GitHubClient:
    def __init__(self, token: str, api_base: str = "https://api.github.com") -> None:
        self.token = token
        self.api_base = api_base.rstrip("/")

    def request(
        self,
        path: str,
        *,
        method: str = "GET",
        body: dict[str, Any] | None = None,
    ) -> tuple[int, Any]:
        url = f"{self.api_base}/{path.lstrip('/')}"
        return http_json(
            url,
            method=method,
            body=body,
            headers={
                "Authorization": f"Bearer {self.token}",
                "Accept": "application/vnd.github+json",
                "X-GitHub-Api-Version": "2022-11-28",
            },
        )


def parse_package_specs(raw: str) -> list[tuple[str, str]]:
    specs: list[tuple[str, str]] = []
    for part in raw.split(","):
        item = part.strip()
        if not item:
            continue
        if "@" not in item:
            raise ValueError(f"Expected <package>@<version>, got: {item!r}")
        pkg, ver = item.split("@", 1)
        pkg, ver = pkg.strip(), ver.strip()
        if not pkg or not ver:
            raise ValueError(f"Empty package or version in: {item!r}")
        specs.append((pkg, ver))
    return specs


def parse_repo_list(raw: str) -> list[str]:
    seen: set[str] = set()
    repos: list[str] = []
    for part in raw.replace("\n", ",").split(","):
        item = part.strip()
        if not item:
            continue
        key = item.lower()
        if key not in seen:
            seen.add(key)
            repos.append(item)
    return repos


def nuget_flat_contains(pkg_id: str, version: str) -> bool:
    lower_id = pkg_id.lower()
    status, data = http_json(f"https://api.nuget.org/v3-flatcontainer/{lower_id}/index.json")
    if status != 200 or not isinstance(data, dict):
        return False
    versions = data.get("versions") or []
    return any(str(v).lower() == version.lower() for v in versions)


def nuget_registration_contains(pkg_id: str, version: str) -> bool:
    lower_id = pkg_id.lower()
    lower_ver = version.lower()
    status, data = http_json(f"https://api.nuget.org/v3/registration5-gz-semver2/{lower_id}/index.json")
    if status != 200 or not isinstance(data, dict):
        return False
    for page in data.get("items") or []:
        leaves = page.get("items")
        if leaves is None and isinstance(page.get("@id"), str):
            p_status, p_data = http_json(page["@id"])
            leaves = p_data.get("items") if p_status == 200 and isinstance(p_data, dict) else []
        for leaf in leaves or []:
            entry = leaf.get("catalogEntry") if isinstance(leaf, dict) else None
            if isinstance(entry, dict) and str(entry.get("version", "")).lower() == lower_ver:
                return True
    return False


def wait_for_nuget(specs: list[tuple[str, str]], timeout_s: int, poll_s: int = 15) -> bool:
    if not specs:
        return True
    deadline = time.monotonic() + timeout_s
    pending = list(specs)
    while pending:
        still_pending: list[tuple[str, str]] = []
        for pkg, ver in pending:
            flat_ok = nuget_flat_contains(pkg, ver)
            # Renovate and `dotnet tool` read the registration index, which can lag the flat container by minutes.
            # Poked on the flat container alone, Renovate finds no update (SDK 7.0.2, 2026-12-27).
            reg_ok = flat_ok and nuget_registration_contains(pkg, ver)
            if flat_ok and reg_ok:
                print(f"NuGet ready: {pkg} {ver}")
            else:
                still_pending.append((pkg, ver))
                print(f"Waiting on NuGet: {pkg} {ver} (flat={flat_ok}, registration={reg_ok})")
        pending = still_pending
        if not pending:
            return True
        if time.monotonic() >= deadline:
            print(f"::error::Timed out waiting on NuGet for: {pending}", file=sys.stderr)
            return False
        time.sleep(poll_s)
    return True


def read_repo_variable(gh: GitHubClient, repo: str, name: str, default: str = "") -> str:
    status, data = gh.request(f"repos/{repo}/actions/variables/{urllib.parse.quote(name, safe='')}")
    if status == 200 and isinstance(data, dict) and isinstance(data.get("value"), str):
        return data["value"].strip()
    return default


def is_auto_cascade_paused(gh: GitHubClient, sdk_repo: str) -> tuple[bool, str]:
    auto = read_repo_variable(gh, sdk_repo, "AUTO_CASCADE", default="true").lower()
    return auto in ("false", "0", "no", "off"), auto


def toggle_manual_job_checkbox(body: str) -> tuple[str, str]:
    """Returns (new_body, state) where state is 'checked', 'already-checked', or 'missing'."""
    if MANUAL_JOB_UNCHECKED in body:
        return body.replace(MANUAL_JOB_UNCHECKED, MANUAL_JOB_CHECKED, 1), "checked"
    if MANUAL_JOB_CHECKED in body:
        return body, "already-checked"
    return body, "missing"


def find_dependency_dashboard(gh: GitHubClient, repo: str) -> tuple[int, dict[str, Any] | None, str]:
    status, data = gh.request(f"repos/{repo}/issues?state=open&per_page=50")
    if status != 200:
        msg = data.get("message", "") if isinstance(data, dict) else ""
        return status, None, f"HTTP {status} {msg}".strip()
    if not isinstance(data, list):
        return 500, None, "Unexpected issues response"
    for issue in data:
        if not isinstance(issue, dict) or "pull_request" in issue:
            continue
        if str(issue.get("title", "")).strip().lower() == "dependency dashboard":
            return 200, issue, ""
    return 404, None, "No open Dependency Dashboard issue"


def poke_repo(gh: GitHubClient, repo: str) -> dict[str, Any]:
    status, issue, err = find_dependency_dashboard(gh, repo)
    if status != 200 or issue is None:
        return {"repo": repo, "poke": "error", "detail": err, "issueNumber": None}

    number = issue["number"]
    body = str(issue.get("body") or "")
    new_body, state = toggle_manual_job_checkbox(body)
    if state == "missing":
        return {
            "repo": repo,
            "poke": "error",
            "detail": f"Issue #{number} has no manual-job checkbox",
            "issueNumber": number,
        }
    if state == "already-checked":
        return {"repo": repo, "poke": "already-queued", "detail": f"#{number} already checked", "issueNumber": number}

    p_status, p_data = gh.request(
        f"repos/{repo}/issues/{number}",
        method="PATCH",
        body={"body": new_body},
    )
    if p_status != 200:
        msg = p_data.get("message", "") if isinstance(p_data, dict) else ""
        return {
            "repo": repo,
            "poke": "error",
            "detail": f"PATCH #{number} failed: HTTP {p_status} {msg}".strip(),
            "issueNumber": number,
        }
    return {"repo": repo, "poke": "poked", "detail": f"Ticked #{number}", "issueNumber": number}


def is_checkbox_unchecked(gh: GitHubClient, repo: str, issue_number: int) -> bool:
    status, issue = gh.request(f"repos/{repo}/issues/{issue_number}")
    if status != 200 or not isinstance(issue, dict):
        return False
    return MANUAL_JOB_UNCHECKED in str(issue.get("body") or "")


def expected_sdk_version(packages: str) -> str | None:
    if not packages:
        return None
    return next((ver for pkg, ver in parse_package_specs(packages) if pkg.lower() == SDK_PACKAGE.lower()), None)


def pinned_sdk_version(gh: GitHubClient, repo: str) -> str | None:
    """The ANcpLua.NET.Sdk version in the default branch's global.json; None when it pins none or can't be read."""
    status, data = gh.request(f"repos/{repo}/contents/global.json")
    if status != 200 or not isinstance(data, dict):
        return None
    try:
        sdks = json.loads(base64.b64decode(data.get("content") or "")).get("msbuild-sdks") or {}
    except (ValueError, AttributeError):
        return None
    return next((str(v) for k, v in sdks.items() if k.lower() == SDK_PACKAGE.lower()), None)


def inspect_renovate_pr(gh: GitHubClient, repo: str, since_ts: float) -> dict[str, Any]:
    owner = repo.split("/", 1)[0]
    all_prs: list[dict[str, Any]] = []
    api_errors: list[str] = []

    for branch in RENOVATE_BRANCHES:
        head = urllib.parse.quote(f"{owner}:{branch}", safe="")
        status, prs = gh.request(f"repos/{repo}/pulls?state=all&head={head}&sort=updated&direction=desc&per_page=5")
        if status != 200 or not isinstance(prs, list):
            api_errors.append(f"{branch}: HTTP {status}")
            continue
        all_prs.extend(prs)

    if not all_prs and api_errors:
        return {"state": "api-error", "detail": "; ".join(api_errors)}

    open_prs = [p for p in all_prs if p.get("state") == "open"]
    if open_prs:
        inspected = [inspect_open_pr_ci(gh, repo, pr) for pr in open_prs]
        for priority in ("failed", "pending", "green-open"):
            match = next((item for item in inspected if item["state"] == priority), None)
            if match is not None:
                return match
        return inspected[0]

    merged_prs = [
        p for p in all_prs if p.get("merged_at") and parse_iso(p.get("merged_at")) >= since_ts - 5
    ]
    if merged_prs:
        merged_prs.sort(key=lambda p: parse_iso(p.get("merged_at")), reverse=True)
        merged_pr = merged_prs[0]
        return {
            "state": "merged",
            "prNumber": merged_pr["number"],
            "prUrl": merged_pr["html_url"],
            "prTitle": merged_pr.get("title", ""),
            "mergeCommit": merged_pr.get("merge_commit_sha"),
            "detail": f"Auto-merged #{merged_pr['number']}",
        }

    return {"state": "none", "detail": "No open ancplua-sdk Renovate PR"}


def inspect_open_pr_ci(gh: GitHubClient, repo: str, pr: dict[str, Any]) -> dict[str, Any]:
    sha = (pr.get("head") or {}).get("sha", "")
    pr_num = pr["number"]
    pr_url = pr["html_url"]
    pr_title = pr.get("title", "")

    failed_runs: list[dict[str, Any]] = []
    pending_runs: list[str] = []
    passed_runs: list[str] = []

    if sha:
        r_status, r_data = gh.request(f"repos/{repo}/actions/runs?head_sha={sha}&per_page=30")
        if r_status == 200 and isinstance(r_data, dict):
            latest_by_wf: dict[str, dict[str, Any]] = {}
            for run in r_data.get("workflow_runs") or []:
                wf = str(run.get("workflow_id") or run.get("name") or run.get("id"))
                prev = latest_by_wf.get(wf)
                if prev is None or parse_iso(run.get("updated_at")) > parse_iso(prev.get("updated_at")):
                    latest_by_wf[wf] = run
            for run in latest_by_wf.values():
                name = str(run.get("name") or "workflow")
                if run.get("status") != "completed":
                    pending_runs.append(name)
                elif run.get("conclusion") in FAILED_CONCLUSIONS:
                    failed_runs.append(
                        {"id": run["id"], "name": name, "conclusion": run.get("conclusion"), "url": run.get("html_url", "")}
                    )
                elif run.get("conclusion") in SUCCESS_CONCLUSIONS:
                    passed_runs.append(name)

        s_status, s_data = gh.request(f"repos/{repo}/commits/{sha}/status")
        if s_status == 200 and isinstance(s_data, dict):
            for st in s_data.get("statuses") or []:
                ctx = str(st.get("context") or "status")
                st_state = st.get("state")
                if st_state in ("failure", "error"):
                    failed_runs.append({"id": None, "name": ctx, "conclusion": st_state, "url": st.get("target_url", "")})
                elif st_state == "pending":
                    pending_runs.append(ctx)

    if failed_runs:
        first = failed_runs[0]
        cmd = f"`gh run view {first['id']} --repo {repo} --log-failed`" if first.get("id") else first.get("url", "")
        names = ", ".join(r["name"] for r in failed_runs)
        return {
            "state": "failed",
            "prNumber": pr_num,
            "prUrl": pr_url,
            "prTitle": pr_title,
            "failedRuns": failed_runs,
            "detail": f"Failed: {names}",
            "action": cmd,
        }

    if pending_runs:
        return {
            "state": "pending",
            "prNumber": pr_num,
            "prUrl": pr_url,
            "prTitle": pr_title,
            "detail": f"CI running ({', '.join(pending_runs[:3])})",
        }

    if passed_runs:
        return {
            "state": "green-open",
            "prNumber": pr_num,
            "prUrl": pr_url,
            "prTitle": pr_title,
            "detail": f"{len(passed_runs)} workflow(s) green, awaiting merge",
        }

    return {
        "state": "pending",
        "prNumber": pr_num,
        "prUrl": pr_url,
        "prTitle": pr_title,
        "detail": "PR open, waiting for CI",
    }


def format_scorecard(title: str, rows: list[dict[str, Any]]) -> str:
    lines = [
        f"### {title}",
        "",
        "| Repo | Status | PR | Details |",
        "| --- | --- | --- | --- |",
    ]
    badge = {
        "merged": "✅ Merged",
        "up-to-date": "✅ Up to date",
        "green-open": "🟢 Green (awaiting merge)",
        "pending": "⏳ Pending",
        "failed": "❌ CI Failed",
        "stale": "❌ Stale",
        "error": "⚠️ Error",
        "poked": "🔔 Poked",
        "already-queued": "🔔 Already queued",
    }
    for row in rows:
        repo = row["repo"]
        st = badge.get(row["status"], row["status"])
        pr_cell = f"[#{row['prNumber']}]({row['prUrl']})" if row.get("prNumber") and row.get("prUrl") else "-"
        detail = row.get("detail", "")
        if row.get("action"):
            detail = f"{detail} · {row['action']}"
        lines.append(f"| `{repo}` | {st} | {pr_cell} | {detail} |")
    return "\n".join(lines)


def observe_repos(
    gh: GitHubClient,
    poked_rows: list[dict[str, Any]],
    since_ts: float,
    timeout_minutes: int,
    poll_s: int = 20,
    uncheck_grace_s: int = 35,
    expected_sdk: str | None = None,
) -> tuple[list[dict[str, Any]], bool]:
    results: dict[str, dict[str, Any]] = {}
    unchecked_at: dict[str, float] = {}

    for row in poked_rows:
        repo = row["repo"]
        if row["poke"] == "error":
            results[repo] = {"repo": repo, "status": "error", "detail": row["detail"]}
        else:
            results[repo] = {"repo": repo, "status": "pending", "detail": row["detail"], "issueNumber": row.get("issueNumber")}

    if timeout_minutes <= 0:
        for entry in results.values():
            if entry["status"] == "pending":
                entry["status"] = "poked"
        final_rows = [results[r["repo"]] for r in poked_rows]
        has_failure = any(r["status"] in ("failed", "error", "stale") for r in final_rows)
        return final_rows, not has_failure

    deadline = time.monotonic() + timeout_minutes * 60
    while True:
        all_done = True
        now = time.monotonic()
        for row in poked_rows:
            repo = row["repo"]
            cur = results[repo]
            if cur["status"] in ("merged", "failed", "up-to-date", "error"):
                continue

            pr_info = inspect_renovate_pr(gh, repo, since_ts)
            p_state = pr_info["state"]
            if p_state == "merged":
                # The merged PR may carry only a tool bump (dotcov 139, 2026-12-27): the pin decides.
                pinned = pinned_sdk_version(gh, repo) if expected_sdk else None
                if pinned and pinned != expected_sdk:
                    results[repo] = {
                        "repo": repo,
                        "status": "stale",
                        "prNumber": pr_info["prNumber"],
                        "prUrl": pr_info["prUrl"],
                        "detail": f"{pr_info['detail']}, but global.json still pins {pinned}, not {expected_sdk}",
                    }
                    all_done = False
                    continue
                results[repo] = {
                    "repo": repo,
                    "status": "merged",
                    "prNumber": pr_info["prNumber"],
                    "prUrl": pr_info["prUrl"],
                    "mergeCommit": pr_info.get("mergeCommit"),
                    "detail": pr_info["detail"],
                }
                continue
            if p_state == "failed":
                results[repo] = {
                    "repo": repo,
                    "status": "failed",
                    "prNumber": pr_info["prNumber"],
                    "prUrl": pr_info["prUrl"],
                    "detail": pr_info["detail"],
                    "action": pr_info.get("action", ""),
                }
                continue
            if p_state in ("pending", "green-open"):
                results[repo] = {
                    "repo": repo,
                    "status": p_state,
                    "prNumber": pr_info["prNumber"],
                    "prUrl": pr_info["prUrl"],
                    "detail": pr_info["detail"],
                    "issueNumber": row.get("issueNumber"),
                }
                all_done = False
                continue

            # No open/merged PR yet: check if Mend already processed & unchecked the dashboard.
            issue_num = row.get("issueNumber")
            if issue_num is not None and is_checkbox_unchecked(gh, repo, issue_num):
                first_seen = unchecked_at.setdefault(repo, now)
                if now - first_seen >= uncheck_grace_s:
                    pinned = pinned_sdk_version(gh, repo) if expected_sdk else None
                    if pinned and pinned != expected_sdk:
                        results[repo] = {
                            "repo": repo,
                            "status": "stale",
                            "detail": f"Renovate ran (#{issue_num} unchecked) without a PR; "
                            f"global.json still pins {pinned}, not {expected_sdk}",
                            "issueNumber": issue_num,
                        }
                        all_done = False
                        continue
                    results[repo] = {
                        "repo": repo,
                        "status": "up-to-date",
                        "detail": f"Renovate ran (#{issue_num} unchecked), no update needed",
                    }
                    continue
                results[repo] = {
                    "repo": repo,
                    "status": "pending",
                    "detail": f"Renovate finished #{issue_num}, checking for PR...",
                    "issueNumber": issue_num,
                }
            all_done = False

        if all_done or now >= deadline:
            break
        time.sleep(poll_s)

    final_rows = [results[r["repo"]] for r in poked_rows]
    has_failure = any(r["status"] in ("failed", "error", "stale") for r in final_rows)
    return final_rows, not has_failure


def find_sdk_release_version(gh: GitHubClient, sdk_repo: str, merge_sha: str, run_created_at: str | None) -> str | None:
    rel_status, rel_data = gh.request(f"repos/{sdk_repo}/releases?per_page=5")
    if rel_status != 200 or not isinstance(rel_data, list):
        return None
    run_ts = parse_iso(run_created_at)
    for rel in rel_data:
        tag = str(rel.get("tag_name") or "")
        if not tag.startswith("v"):
            continue
        if rel.get("target_commitish") == merge_sha or (run_ts > 0 and parse_iso(rel.get("published_at")) >= run_ts - 5):
            return tag.lstrip("v")
    return None


def wait_for_sdk_publish(
    gh: GitHubClient,
    sdk_repo: str,
    merge_sha: str,
    timeout_s: int = 900,
    poll_s: int = 15,
) -> tuple[bool, str | None, str]:
    deadline = time.monotonic() + timeout_s
    run_id: int | None = None
    while time.monotonic() < deadline:
        status, data = gh.request(
            f"repos/{sdk_repo}/actions/workflows/nuget-publish.yml/runs?branch=main&per_page=10"
        )
        if status == 200 and isinstance(data, dict):
            match = next((r for r in (data.get("workflow_runs") or []) if r.get("head_sha") == merge_sha), None)
            if match is not None:
                run_id = match["id"]
                j_status, j_data = gh.request(f"repos/{sdk_repo}/actions/runs/{run_id}/jobs?per_page=20")
                jobs = j_data.get("jobs") if j_status == 200 and isinstance(j_data, dict) else []
                if isinstance(jobs, list) and jobs:
                    # Fail fast if pack/test/warnings/publish failed.
                    failed_core = [
                        j
                        for j in jobs
                        if j.get("name") in ("pack", "warnings", "publish") or str(j.get("name", "")).startswith("test")
                        if j.get("status") == "completed" and j.get("conclusion") in FAILED_CONCLUSIONS
                    ]
                    if failed_core:
                        names = ", ".join(str(j.get("name")) for j in failed_core)
                        return (
                            False,
                            None,
                            f"nuget-publish.yml failed ({names}): `gh run view {run_id} --repo {sdk_repo} --log-failed`",
                        )

                    pub_job = next((j for j in jobs if j.get("name") == "publish"), None)
                    if pub_job and pub_job.get("status") == "completed":
                        if pub_job.get("conclusion") != "success":
                            return (
                                False,
                                None,
                                f"nuget-publish.yml publish job {pub_job.get('conclusion')}: `gh run view {run_id} --repo {sdk_repo} --log-failed`",
                            )
                        version = find_sdk_release_version(gh, sdk_repo, merge_sha, match.get("created_at"))
                        return True, version, f"nuget-publish.yml publish job succeeded (run {run_id})"

                if match.get("status") == "completed":
                    if match.get("conclusion") != "success":
                        return (
                            False,
                            None,
                            f"nuget-publish.yml failed ({match.get('conclusion')}): `gh run view {run_id} --repo {sdk_repo} --log-failed`",
                        )
                    version = find_sdk_release_version(gh, sdk_repo, merge_sha, match.get("created_at"))
                    return True, version, f"nuget-publish.yml succeeded (run {run_id})"
        time.sleep(poll_s)
    return False, None, f"Timed out waiting for nuget-publish.yml on {merge_sha[:8]} (run={run_id})"


def cmd_doorbell(args: argparse.Namespace) -> int:
    token = os.environ.get("RELEASE_TRAIN_TOKEN", "").strip()
    if not token:
        print("::error::RELEASE_TRAIN_TOKEN is empty.", file=sys.stderr)
        return 1
    gh = GitHubClient(token)

    if args.packages:
        specs = parse_package_specs(args.packages)
        if not wait_for_nuget(specs, timeout_s=args.nuget_timeout):
            append_summary(f"### Release Train Doorbell\n\n❌ Timed out waiting on NuGet for `{args.packages}`.")
            return 1

    if args.respect_auto_cascade:
        paused, auto = is_auto_cascade_paused(gh, args.sdk_repo)
        if paused:
            append_summary(
                f"### Release Train Doorbell (Paused)\n\n"
                f"`AUTO_CASCADE` on `{args.sdk_repo}` is `{auto}` — held for manual batch `release-train.yml` run.\n"
                f"Packages published: `{args.packages or '(none)'}`."
            )
            return 0

    targets = parse_repo_list(args.targets)
    if args.include_sdk_consumers:
        consumers_raw = read_repo_variable(gh, args.sdk_repo, "TRAIN_CONSUMERS", default="")
        for repo in parse_repo_list(consumers_raw):
            if repo.lower() not in {t.lower() for t in targets}:
                targets.append(repo)

    if not targets:
        append_summary("### Release Train Doorbell\n\nNo target repositories configured; nothing to poke.")
        return 0

    since_ts = time.time()
    poked = [poke_repo(gh, repo) for repo in targets]
    rows, ok = observe_repos(
        gh,
        poked,
        since_ts=since_ts,
        timeout_minutes=args.observe_minutes if args.observe else 0,
        expected_sdk=expected_sdk_version(args.packages),
    )
    heading = f"Release Train Doorbell ({args.packages})" if args.packages else "Release Train Doorbell"
    append_summary(format_scorecard(heading, rows))
    return 0 if ok else 1


def cmd_train(args: argparse.Namespace) -> int:
    token = os.environ.get("RELEASE_TRAIN_TOKEN", "").strip()
    if not token:
        print("::error::RELEASE_TRAIN_TOKEN is empty.", file=sys.stderr)
        return 1
    gh = GitHubClient(token)
    sdk_repo = args.sdk_repo
    consumers = parse_repo_list(args.targets) if args.targets else parse_repo_list(
        read_repo_variable(gh, sdk_repo, "TRAIN_CONSUMERS", default="")
    )

    if args.packages:
        specs = parse_package_specs(args.packages)
        if not wait_for_nuget(specs, timeout_s=args.nuget_timeout):
            append_summary(f"### Release Train\n\n❌ Timed out waiting on NuGet for `{args.packages}`.")
            return 1

    if args.respect_auto_cascade:
        paused, auto = is_auto_cascade_paused(gh, sdk_repo)
        if paused:
            append_summary(
                f"### Release Train (Paused)\n\n"
                f"`AUTO_CASCADE` on `{sdk_repo}` is `{auto}` — held for manual `release-train.yml` run.\n"
                f"Packages published: `{args.packages or '(none)'}`."
            )
            return 0

    if args.mode == "observe-only":
        since_ts = time.time() - 3600
        all_targets = [sdk_repo] + [r for r in consumers if r.lower() != sdk_repo.lower()]
        rows: list[dict[str, Any]] = []
        for repo in all_targets:
            pr_info = inspect_renovate_pr(gh, repo, since_ts)
            st = pr_info["state"]
            rows.append(
                {
                    "repo": repo,
                    "status": "up-to-date" if st == "none" else ("error" if st == "api-error" else st),
                    "prNumber": pr_info.get("prNumber"),
                    "prUrl": pr_info.get("prUrl"),
                    "detail": pr_info.get("detail", ""),
                    "action": pr_info.get("action", ""),
                }
            )
        append_summary(format_scorecard("Release Train — Live Snapshot (Read-Only)", rows))
        return 1 if any(r["status"] in ("failed", "error") for r in rows) else 0

    stage2_since = time.time()
    expected_sdk = expected_sdk_version(args.packages)
    if args.mode in ("full", "sdk-only"):
        since_ts = time.time()
        sdk_poke = poke_repo(gh, sdk_repo)
        sdk_rows, sdk_ok = observe_repos(
            gh,
            [sdk_poke],
            since_ts=since_ts,
            timeout_minutes=max(1, args.observe_minutes),
        )
        append_summary(format_scorecard(f"Stage 1 — SDK ({sdk_repo})", sdk_rows))
        if not sdk_ok:
            append_summary("❌ Stopped at Stage 1: SDK Renovate PR failed CI. Zero downstream consumers were touched.")
            return 1

        sdk_row = sdk_rows[0]
        if sdk_row["status"] == "merged" and sdk_row.get("mergeCommit"):
            pub_ok, pub_ver, pub_msg = wait_for_sdk_publish(gh, sdk_repo, sdk_row["mergeCommit"])
            append_summary(f"**SDK Publish:** {pub_msg}" + (f" (`ANcpLua.NET.Sdk {pub_ver}`)" if pub_ver else ""))
            if not pub_ok:
                return 1
            stage2_since = time.time()
            if pub_ver:
                if not wait_for_nuget([("ANcpLua.NET.Sdk", pub_ver)], timeout_s=args.nuget_timeout):
                    append_summary(f"❌ Timed out waiting for `ANcpLua.NET.Sdk {pub_ver}` on NuGet.")
                    return 1
                write_github_output({"sdk_version": pub_ver})
                expected_sdk = pub_ver

        if args.mode == "sdk-only":
            return 0

    # Stage 2: fan out to consumers (excluding SDK itself).
    consumer_targets = [r for r in consumers if r.lower() != sdk_repo.lower()]
    if not consumer_targets:
        append_summary("### Stage 2 — Consumers\n\nNo consumer repositories configured in `TRAIN_CONSUMERS`.")
        return 0

    poked = [poke_repo(gh, repo) for repo in consumer_targets]
    rows, ok = observe_repos(
        gh,
        poked,
        since_ts=stage2_since,
        timeout_minutes=args.observe_minutes,
        expected_sdk=expected_sdk,
    )
    heading = f"Stage 2 — Consumers ({args.packages})" if args.packages else "Stage 2 — Consumers"
    append_summary(format_scorecard(heading, rows))
    return 0 if ok else 1


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="ANcpLua Renovate Control Tower")
    sub = parser.add_subparsers(dest="command", required=True)

    p_db = sub.add_parser("doorbell", help="Wait for NuGet, obey AUTO_CASCADE, poke Renovate, optionally observe")
    p_db.add_argument("--packages", default="", help="Comma-separated Package@Version list to wait for on NuGet")
    p_db.add_argument("--targets", default="", help="Comma-separated owner/repo targets to poke")
    p_db.add_argument("--sdk-repo", default="ANcpLua/ANcpLua.NET.Sdk")
    p_db.add_argument("--respect-auto-cascade", action="store_true")
    p_db.add_argument("--include-sdk-consumers", action="store_true")
    p_db.add_argument("--observe", action="store_true")
    p_db.add_argument("--observe-minutes", type=int, default=12)
    p_db.add_argument("--nuget-timeout", type=int, default=NUGET_TIMEOUT_S)
    p_db.set_defaults(func=cmd_doorbell)

    p_tr = sub.add_parser("train", help="Run full, sdk-only, consumers-only, or observe-only release train")
    p_tr.add_argument("--mode", choices=["full", "sdk-only", "consumers-only", "observe-only"], default="full")
    p_tr.add_argument("--sdk-repo", default="ANcpLua/ANcpLua.NET.Sdk")
    p_tr.add_argument("--packages", default="", help="Optional Package@Version list to wait for on NuGet before Stage 1/2")
    p_tr.add_argument("--respect-auto-cascade", action="store_true")
    p_tr.add_argument("--targets", default="", help="Optional comma-separated consumer override")
    p_tr.add_argument("--observe-minutes", type=int, default=12)
    p_tr.add_argument("--nuget-timeout", type=int, default=NUGET_TIMEOUT_S)
    p_tr.set_defaults(func=cmd_train)

    parsed = parser.parse_args(argv)
    return parsed.func(parsed)


if __name__ == "__main__":
    raise SystemExit(main())
