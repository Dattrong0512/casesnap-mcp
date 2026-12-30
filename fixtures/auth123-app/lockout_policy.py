from dataclasses import dataclass

MAX_FAILED_ATTEMPTS = 5


@dataclass
class Account:
    username: str
    password: str
    failed_attempts: int = 0
    locked: bool = False


@dataclass(frozen=True)
class AuthResult:
    authenticated: bool
    locked: bool
    failed_attempts: int
    reason: str


def authenticate(account: Account, password: str) -> AuthResult:
    if account.locked:
        return AuthResult(
            authenticated=False,
            locked=True,
            failed_attempts=account.failed_attempts,
            reason="account_locked",
        )

    if password == account.password:
        account.failed_attempts = 0
        return AuthResult(
            authenticated=True,
            locked=False,
            failed_attempts=0,
            reason="ok",
        )

    account.failed_attempts += 1
    if account.failed_attempts >= MAX_FAILED_ATTEMPTS:
        account.locked = True
        return AuthResult(
            authenticated=False,
            locked=True,
            failed_attempts=account.failed_attempts,
            reason="account_locked",
        )

    return AuthResult(
        authenticated=False,
        locked=False,
        failed_attempts=account.failed_attempts,
        reason="invalid_credentials",
    )


def unlock_account(actor_role: str, account: Account) -> bool:
    if actor_role != "admin":
        raise PermissionError("Only admin role can unlock locked accounts")
    account.locked = False
    account.failed_attempts = 0
    return True
