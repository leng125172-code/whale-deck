"""Compare cleanup previews with native Docker inventory without submitting jobs."""

import unittest
from unittest.mock import Mock, patch

import validate_display_units as validation


class CleanupPreviewTests(unittest.TestCase):
    def test_filters_and_orders_the_native_inventory(self):
        def image(char, **fields):
            return {"Id": "sha256:" + char * 64, "Size": 42, **fields}

        candidates = [
            image("f", Containers=-1, RepoTags=["<none>:<none>"]),
            image("1", RepoTags=["local:release"]),
            image("2", RepoDigests=["local@sha256:" + "b" * 64]),
            image("3", Containers=1),
            image("4", Labels={"io.whaledeck.retain": "1"}),
            image("5", Labels={"io.whaledeck.keep": "true"}),
            image("6", Labels={"io.whaledeck.protected": "true"}),
            image("7", Labels={"io.whaledeck.protected": "FALSE"}),
            image("8"),
        ]
        stopped = [{"ImageID": candidates[-1]["Id"], "State": "exited"}]
        self.assertEqual([candidates[-2], candidates[0]], validation.eligible_images(candidates, stopped))

    def test_same_total_with_a_different_image_fails_validation(self):
        native = {"Id": "sha256:" + "a" * 64, "Size": 42}
        api = Mock()
        api.post.return_value.json.return_value = {
            "planHash": "plan",
            "changes": ["清理未使用的悬空镜像，预计最多回收 42 B", "sha256:" + "b" * 64],
        }
        with (
            patch.object(validation, "authenticate", return_value=(None, None)),
            patch.object(validation, "required_environment", return_value="fixture"),
            patch.object(validation, "Api", return_value=api),
            patch.object(validation, "inventory", return_value=([], [], [])),
            patch.object(validation, "docker_get", side_effect=[[native], []]),
        ):
            with self.assertRaisesRegex(RuntimeError, "preflight"):
                validation.main()
        api.post.assert_called_once_with("containers/prune/plan", {
            "resourceId": None, "parameters": {"images": "true", "volumes": "false"},
        }, 200)
