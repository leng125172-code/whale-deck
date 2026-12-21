import unittest
from copy import deepcopy

from validate_host import validate_storage_usage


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
