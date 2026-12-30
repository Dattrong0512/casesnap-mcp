import pathlib
import sys
import unittest

_APP_DIR = str(pathlib.Path(__file__).resolve().parent.parent)
if _APP_DIR not in sys.path:
    sys.path.insert(0, _APP_DIR)

from lockout_policy import Account, authenticate, unlock_account


class TestLockoutPolicy(unittest.TestCase):
    def test_u01_lock_transition_fourth_to_fifth_failure(self) -> None:
        """AC-01: 4 failures remain unlocked and allow valid login; 5th failure locks."""
        account = Account(username="u01_user", password="CorrectPass1!")

        for attempt in range(1, 5):
            result = authenticate(account, "WrongPassword!")
            self.assertFalse(result.authenticated)
            self.assertFalse(result.locked, f"Attempt {attempt} must not lock account")
            self.assertEqual(result.failed_attempts, attempt)

        ok_result = authenticate(account, "CorrectPass1!")
        self.assertTrue(ok_result.authenticated)
        self.assertFalse(ok_result.locked)
        self.assertEqual(account.failed_attempts, 0)

        for _ in range(4):
            res = authenticate(account, "WrongPassword!")
            self.assertFalse(res.locked)

        fifth = authenticate(account, "WrongPassword!")
        self.assertFalse(fifth.authenticated)
        self.assertTrue(fifth.locked)
        self.assertEqual(fifth.reason, "account_locked")
        self.assertEqual(fifth.failed_attempts, 5)

    def test_u02_locked_account_rejected_even_with_valid_password(self) -> None:
        """AC-02: Locked account is rejected even when valid password is supplied."""
        account = Account(
            username="u02_user",
            password="CorrectPass1!",
            failed_attempts=5,
            locked=True,
        )

        result = authenticate(account, "CorrectPass1!")
        self.assertFalse(result.authenticated)
        self.assertTrue(result.locked)
        self.assertEqual(result.reason, "account_locked")

    def test_u03_admin_can_unlock_and_user_can_authenticate(self) -> None:
        """AC-03: Only admin can unlock; once unlocked, user can authenticate."""
        account = Account(
            username="u03_user",
            password="CorrectPass1!",
            failed_attempts=5,
            locked=True,
        )

        with self.assertRaises(PermissionError):
            unlock_account("guest", account)
        self.assertTrue(account.locked)

        unlocked = unlock_account("admin", account)
        self.assertTrue(unlocked)
        self.assertFalse(account.locked)
        self.assertEqual(account.failed_attempts, 0)

        result = authenticate(account, "CorrectPass1!")
        self.assertTrue(result.authenticated)
        self.assertEqual(result.reason, "ok")


if __name__ == "__main__":
    unittest.main()
