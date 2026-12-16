"""Test-only SFTP server for Ferry's SftpRemote integration tests.

Usage (in a venv with `pip install asyncssh`):
    python sftp_test_server.py <root_dir> <port> <user> <password>
Then:  set FERRY_SFTP_TEST=127.0.0.1:<port>:<user>:<password>  and run `dotnet test`.
Binds to 127.0.0.1 only. A fresh host key is generated on every start.
"""
import asyncio
import os
import sys

import asyncssh

root, port, user, password = sys.argv[1], int(sys.argv[2]), sys.argv[3], sys.argv[4]
os.makedirs(root, exist_ok=True)


class Server(asyncssh.SSHServer):
    def begin_auth(self, username):
        return True

    def password_auth_supported(self):
        return True

    def validate_password(self, username, pw):
        return username == user and pw == password


async def main():
    key = asyncssh.generate_private_key("ssh-ed25519")
    await asyncssh.create_server(
        Server, "127.0.0.1", port, server_host_keys=[key],
        sftp_factory=lambda chan: asyncssh.SFTPServer(chan, chroot=os.path.abspath(root).encode()))
    print("ready", flush=True)
    await asyncio.Future()


asyncio.run(main())
