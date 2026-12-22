import unittest
from copy import deepcopy

from validate_host import validate_storage_usage, validate_docker_usage, check_docker_usage
from unittest.mock import Mock, patch


class HostStorageUsageTests(unittest.TestCase):
    def setUp(self):
        self.devices = [{"attributes": {"mountPoints": "/", "usedBytes": "83", "availableBytes": "8",
                                        "filesystemSizeBytes": "100", "usagePercent": "92"}}]
        self.rows = [{"type": "StorageRoot", "name": path, "state": "Partial", "isProtected": True,
                      "attributes": {"entries": "4", "skipped": "1", "allocatedBytes": "4096"}}
                     for path in ("/var/log", "/var/cache")]
        self.rows.append({"type": "StorageDirectory", "name": "/var/log/journal", "state": "Partial",
                          "isProtected": True, "attributes": {"root": "/var/log", "allocatedBytes": "1024"}})

    def test_usage_and_scope(self):
        validate_storage_usage(self.devices, self.rows)
        for index, key, value in [(0, "state", "Unavailable"), (1, "isProtected", False),
                                  (2, "name", "/var/log/../private"), (2, "name", "/var/cache/journal")]:
            rows = deepcopy(self.rows)
            rows[index][key] = value
            with self.assertRaises(RuntimeError):
                validate_storage_usage(self.devices, rows)
        for rows in (self.rows[1:], self.rows + self.rows):
            with self.assertRaises(RuntimeError):
                validate_storage_usage(self.devices, rows)

    def test_counts_and_reserved_space(self):
        for index, key, value in [(0, "entries", "20001"), (2, "allocatedBytes", "8192")]:
            rows = deepcopy(self.rows)
            rows[index]["attributes"][key] = value
            with self.assertRaises(RuntimeError):
                validate_storage_usage(self.devices, rows)
        self.devices[0]["attributes"]["usagePercent"] = "83"
        with self.assertRaises(RuntimeError):
            validate_storage_usage(self.devices, self.rows)


class DockerUsageTests(unittest.TestCase):
    def setUp(self):
        self.pending = [{"type": "DockerUsage", "isProtected": True, "name": "summary",
                         "state": "Running", "attributes": {}}]
        self.rows = [{"type": "DockerUsage", "isProtected": True, "name": name, "state": "Complete",
                      "attributes": {"count": "2", "sizeBytes": "1024", "sampledAt": "2026-12-21T01:02:03.1234567+00:00"}}
                     for name in ("images", "build-cache")]
        self.rows[1]["attributes"].update(sharedBytes="512", reclaimableBytes="600")

    def test_waits_for_single_snapshot_without_adding_estimates(self):
        response = Mock(headers={"Cache-Control": "no-store"})
        response.json.side_effect = [self.pending, self.rows]
        with patch("validate_host.request", return_value=response) as request, patch("validate_host.time.sleep"):
            check_docker_usage(Mock())
            self.assertEqual(request.call_count, 2)

    def test_rejects_partial_duplicate_stale_and_excess_data(self):
        for invalid in (self.rows[:1], self.rows[:1] * 2, self.pending + self.rows):
            with self.assertRaises(RuntimeError):
                validate_docker_usage(invalid)
        for key, value in (("sampledAt", "2026-12-21T01:03:03Z"), ("activeCount", "3"),
                           ("sharedBytes", "1025"), ("count", "-1"), ("labels", {})):
            rows = deepcopy(self.rows)
            rows[0]["attributes"][key] = value
            with self.assertRaises(RuntimeError):
                validate_docker_usage(rows)
