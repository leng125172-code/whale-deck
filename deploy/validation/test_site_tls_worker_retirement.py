"""The reload check must retire every old worker, within the existing budget."""
import unittest
from validate_site_tls_native import wait_for_worker_retirement


class WorkerRetirementTests(unittest.TestCase):
    def test_new_worker_alone_does_not_prove_old_workers_retired(self):
        snapshots = iter([{'7': '100', '8': '101', '9': '200'}, {'8': '101', '9': '200'}, {'9': '200'}])
        observed = []
        def observe():
            value = next(snapshots); observed.append(value); return value
        actual = wait_for_worker_retirement({'7': '100', '8': '101'}, observe, 5, now=lambda: 0, pause=lambda _: None)
        self.assertEqual(actual, {'9': '200'})
        self.assertEqual(len(observed), 3)

    def test_reused_pid_requires_a_different_process_start(self):
        actual = wait_for_worker_retirement({'7': '100'}, lambda: {'7': '200'}, 5, now=lambda: 0)
        self.assertEqual(actual, {'7': '200'})

    def test_expired_budget_refuses_live_old_workers_or_no_new_worker(self):
        for snapshot in [{'7': '100', '9': '200'}, {'9': '200'}, {}]:
            with self.subTest(snapshot=snapshot), self.assertRaises(TimeoutError):
                wait_for_worker_retirement({'7': '100'}, lambda: snapshot, 5, now=lambda: 5)

    def test_empty_original_snapshot_is_not_a_reload_proof(self):
        with self.assertRaises(AssertionError):
            wait_for_worker_retirement({}, lambda: {'9': '200'}, 5)


if __name__ == '__main__':
    unittest.main()
