#!/usr/bin/env python3
"""通过 VMware VNC 通道向 Win7 登录界面注入密码。

合成输入（SendInput / keybd_event / 扫描码）会被 VMware 的 RAW INPUT 过滤，
但 VNC 走的是网络协议，客户机侧等同于真实 PS/2 事件，可以穿透。
"""
import socket
import struct
import sys
import time

HOST = "127.0.0.1"
PORT = int(sys.argv[1]) if len(sys.argv) > 1 else 5901
PASSWORD = sys.argv[2] if len(sys.argv) > 2 else "123456"


def recvn(sock, n):
    buf = b""
    while len(buf) < n:
        chunk = sock.recv(n - len(buf))
        if not chunk:
            raise EOFError("connection closed by server")
        buf += chunk
    return buf


def main():
    sock = socket.create_connection((HOST, PORT), timeout=15)
    sock.settimeout(15)

    version = recvn(sock, 12)
    print("server version:", version.decode(errors="replace").strip())
    sock.sendall(b"RFB 003.008\n")

    count = recvn(sock, 1)[0]
    if count == 0:
        reason_len = struct.unpack(">I", recvn(sock, 4))[0]
        print("server refused:", recvn(sock, reason_len).decode(errors="replace"))
        return 2
    types = list(recvn(sock, count))
    print("security types:", types)

    if 1 in types:
        sock.sendall(bytes([1]))  # None
        result = struct.unpack(">I", recvn(sock, 4))[0]
        print("security result:", result)
        if result != 0:
            return 3
    else:
        print("no 'None' auth offered — VNC password required")
        return 4

    sock.sendall(bytes([1]))  # ClientInit, shared
    width, height = struct.unpack(">HH", recvn(sock, 4))
    recvn(sock, 16)  # pixel format
    name_len = struct.unpack(">I", recvn(sock, 4))[0]
    name = recvn(sock, name_len).decode(errors="replace")
    print(f"desktop: {width}x{height}  name={name!r}")

    def key(keysym, down):
        sock.sendall(struct.pack(">BBHI", 4, 1 if down else 0, 0, keysym))

    time.sleep(1.0)
    for ch in PASSWORD:
        key(ord(ch), True)
        time.sleep(0.06)
        key(ord(ch), False)
        time.sleep(0.06)
    time.sleep(0.4)
    key(0xFF0D, True)  # Return
    time.sleep(0.1)
    key(0xFF0D, False)
    print(f"sent {len(PASSWORD)} chars + Return")
    time.sleep(0.5)
    sock.close()
    return 0


if __name__ == "__main__":
    sys.exit(main())
