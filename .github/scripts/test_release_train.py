#!/usr/bin/env python3
"""Unit tests for .github/scripts/release_train.py."""

import base64
import json
import os
import unittest
from unittest import mock

import release_train as rt


class FakeGitHub:
    def __init__(self, routes: dict[tuple[str, str], tuple[int, object]]) -> None:
        self.routes = routes
        self.calls: list[tuple[str, str]] = []

    def request(self, path: str, *, method: str = "GET", body=None):
        self.calls.append((method, path))
        return self.routes.get((method, path), (404, {"message": "not found"}))


class ReleaseTrainTests(unittest.TestCase):
    def test_parse_package_specs(self) -> None:
        self.assertEqual(
            rt.parse_package_specs("ANcpLua.Ward@1.0.2, ANcpLua.Ward.Cli@1.0.2"),
            [("ANcpLua.Ward", "1.0.2"), ("ANcpLua.Ward.Cli", "1.0.2")],
        )
        with self.assertRaises(ValueError):
            rt.parse_package_specs("ANcpLua.Ward")

    def test_parse_repo_list_deduplicates_case_insensitively(self) -> None:
        self.assertEqual(
            rt.parse_repo_list("ANcpLua/Ward, ancpLua/ward,\nANcpLua/nami "),
            ["ANcpLua/Ward", "ANcpLua/nami"],
        )

    def test_toggle_manual_job_checkbox(self) -> None:
        body = "Dashboard\n- [ ] <!-- manual job -->Check this box\n"
        updated, state = rt.toggle_manual_job_checkbox(body)
        self.assertEqual(state, "checked")
        self.assertIn("- [x] <!-- manual job -->Check this box", updated)

        updated2, state2 = rt.toggle_manual_job_checkbox(updated)
        self.assertEqual(state2, "already-checked")
        self.assertEqual(updated2, updated)

        _, state3 = rt.toggle_manual_job_checkbox("No checkbox here")
        self.assertEqual(state3, "missing")

    def test_inspect_renovate_pr_finds_major_branch_and_failed_run(self) -> None:
        gh = FakeGitHub(
            {
                ("GET", "repos/ANcpLua/nami/pulls?state=all&head=ANcpLua%3Arenovate%2Fancplua-sdk&sort=updated&direction=desc&per_page=5"): (200, []),
                ("GET", "repos/ANcpLua/nami/pulls?state=all&head=ANcpLua%3Arenovate%2Fmajor-ancplua-sdk&sort=updated&direction=desc&per_page=5"): (
                    200,
                    [
                        {
                            "number": 193,
                            "state": "open",
                            "html_url": "https://github.com/ANcpLua/nami/pull/193",
                            "title": "deps: Update dependency ANcpLua.NET.Sdk to v7",
                            "head": {"sha": "abc123"},
                        }
                    ],
                ),
                ("GET", "repos/ANcpLua/nami/actions/runs?head_sha=abc123&per_page=30"): (
                    200,
                    {
                        "workflow_runs": [
                            {
                                "id": 999,
                                "workflow_id": 1,
                                "name": "CI",
                                "status": "completed",
                                "conclusion": "failure",
                                "updated_at": "2026-12-27T17:00:00Z",
                                "html_url": "https://github.com/ANcpLua/nami/actions/runs/999",
                            }
                        ]
                    },
                ),
                ("GET", "repos/ANcpLua/nami/commits/abc123/status"): (200, {"statuses": []}),
            }
        )
        res = rt.inspect_renovate_pr(gh, "ANcpLua/nami", since_ts=0.0)
        self.assertEqual(res["state"], "failed")
        self.assertEqual(res["prNumber"], 193)
        self.assertIn("gh run view 999 --repo ANcpLua/nami --log-failed", res["action"])

    def test_doorbell_respects_auto_cascade_false(self) -> None:
        gh = FakeGitHub(
            {
                ("GET", "repos/ANcpLua/ANcpLua.NET.Sdk/actions/variables/AUTO_CASCADE"): (200, {"value": "false"}),
            }
        )
        with (
            mock.patch.dict(os.environ, {"RELEASE_TRAIN_TOKEN": "tok"}, clear=False),
            mock.patch.object(rt, "GitHubClient", return_value=gh),
            mock.patch.object(rt, "append_summary") as summary_mock,
        ):
            rc = rt.main(
                [
                    "doorbell",
                    "--targets",
                    "ANcpLua/ANcpLua.NET.Sdk",
                    "--respect-auto-cascade",
                ]
            )
        self.assertEqual(rc, 0)
        # Never touched issues API when paused.
        self.assertEqual(gh.calls, [("GET", "repos/ANcpLua/ANcpLua.NET.Sdk/actions/variables/AUTO_CASCADE")])
        self.assertIn("Paused", summary_mock.call_args.args[0])

    def test_observe_repos_marks_poke_error_as_failure(self) -> None:
        gh = FakeGitHub({})
        rows, ok = rt.observe_repos(
            gh,
            [{"repo": "ANcpLua/Paperless", "poke": "error", "detail": "HTTP 403", "issueNumber": None}],
            since_ts=0.0,
            timeout_minutes=0,
        )
        self.assertFalse(ok)
        self.assertEqual(rows[0]["status"], "error")

    def test_wait_for_nuget_needs_the_registration_index_for_every_package(self) -> None:
        with (
            mock.patch.object(rt, "nuget_flat_contains", return_value=True),
            mock.patch.object(rt, "nuget_registration_contains", return_value=False),
        ):
            self.assertFalse(rt.wait_for_nuget([("ANcpLua.NET.Sdk", "7.0.2")], timeout_s=0))

    def observe_without_pr(self, pinned: str) -> tuple[list[dict], bool]:
        content = base64.b64encode(json.dumps({"msbuild-sdks": {"ANcpLua.NET.Sdk": pinned}}).encode()).decode()
        gh = FakeGitHub(
            {
                ("GET", "repos/ANcpLua/Ward/contents/global.json"): (200, {"content": content}),
                ("GET", "repos/ANcpLua/Ward/issues/3"): (200, {"body": rt.MANUAL_JOB_UNCHECKED}),
            }
        )
        with mock.patch.object(rt, "inspect_renovate_pr", return_value={"state": "none"}):
            return rt.observe_repos(
                gh,
                [{"repo": "ANcpLua/Ward", "poke": "poked", "detail": "", "issueNumber": 3}],
                since_ts=0,
                timeout_minutes=0.001,
                poll_s=0,
                uncheck_grace_s=0,
                expected_sdk="7.0.2",
            )

    def test_observe_repos_reports_an_old_pin_as_stale(self) -> None:
        rows, ok = self.observe_without_pr("7.0.0")
        self.assertFalse(ok)
        self.assertEqual(rows[0]["status"], "stale")

    def test_observe_repos_reports_the_expected_pin_as_up_to_date(self) -> None:
        rows, ok = self.observe_without_pr("7.0.2")
        self.assertTrue(ok)
        self.assertEqual(rows[0]["status"], "up-to-date")

    def test_wait_for_sdk_publish_finishes_when_publish_job_succeeds(self) -> None:
        gh = FakeGitHub(
            {
                ("GET", "repos/ANcpLua/ANcpLua.NET.Sdk/actions/workflows/nuget-publish.yml/runs?branch=main&per_page=10"): (
                    200,
                    {
                        "workflow_runs": [
                            {
                                "id": 555,
                                "head_sha": "deadbeef",
                                "status": "in_progress",
                                "conclusion": None,
                                "created_at": "2026-12-27T17:00:00Z",
                            }
                        ]
                    },
                ),
                ("GET", "repos/ANcpLua/ANcpLua.NET.Sdk/actions/runs/555/jobs?per_page=20"): (
                    200,
                    {
                        "jobs": [
                            {"name": "pack", "status": "completed", "conclusion": "success"},
                            {"name": "publish", "status": "completed", "conclusion": "success"},
                            {"name": "doorbell", "status": "in_progress", "conclusion": None},
                        ]
                    },
                ),
                ("GET", "repos/ANcpLua/ANcpLua.NET.Sdk/releases?per_page=5"): (
                    200,
                    [
                        {
                            "tag_name": "v7.0.1",
                            "target_commitish": "deadbeef",
                            "published_at": "2026-12-27T17:05:00Z",
                        }
                    ],
                ),
            }
        )
        ok, ver, msg = rt.wait_for_sdk_publish(gh, "ANcpLua/ANcpLua.NET.Sdk", "deadbeef", timeout_s=5, poll_s=0)
        self.assertTrue(ok)
        self.assertEqual(ver, "7.0.1")
        self.assertIn("555", msg)

    def test_format_scorecard_includes_pr_link_and_failure_command(self) -> None:
        md = rt.format_scorecard(
            "Stage 2",
            [
                {
                    "repo": "ANcpLua/nami",
                    "status": "failed",
                    "prNumber": 188,
                    "prUrl": "https://github.com/ANcpLua/nami/pull/188",
                    "detail": "Failed: warnings",
                    "action": "`gh run view 12345 --repo ANcpLua/nami --log-failed`",
                },
                {
                    "repo": "ANcpLua/dotcov",
                    "status": "merged",
                    "prNumber": 140,
                    "prUrl": "https://github.com/ANcpLua/dotcov/pull/140",
                    "detail": "Auto-merged #140",
                },
            ],
        )
        self.assertIn("| `ANcpLua/nami` | ❌ CI Failed | [#188](https://github.com/ANcpLua/nami/pull/188) |", md)
        self.assertIn("gh run view 12345 --repo ANcpLua/nami --log-failed", md)
        self.assertIn("| `ANcpLua/dotcov` | ✅ Merged | [#140](https://github.com/ANcpLua/dotcov/pull/140) |", md)


if __name__ == "__main__":
    unittest.main()
