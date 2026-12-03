#!/usr/bin/env python3
"""通过 VMware VNC 通道在客户机里执行命令（Win+R）。

合成输入被 VMware 过滤，但 VNC 是网络协议，客户机侧等同真实输入。

用法：python vnc-run.py 5901 "命令或路径"
"""
import socket
import struct
import sys
import time

HOST = "127.0.0.1"

KEYSYM = {
    " ": 0x20, "-": 0x2D, ".": 0x2E, "\\": 0x5C, "/": 0x2F, ":": 0x3A,
    '"': 0x22, "'": 0x27, "_": 0x5F, "%": 0x25, "&": 0x26, "=": 0x3D,
    "(": 0x28, ")": 0x29, "[": 0x5B, "]": 0x5D, ";": 0x3B, ",": 0x2C,
}
SHIFTED = {'"', "_", "%", "&", "(", ")", ":"}


def recvn(sock, n):
    buf = b""
    while len(buf) < n:
        chunk = sock.recv(n - len(buf))
        if not chunk:
            raise EOFError("closed")
        buf += chunk
    return buf


def keysym_for(ch):
    if ch in KEYSYM:
        return KEYSYM[ch]
    if "a" <= ch <= "z":
        return ord(ch)
    if "A" <= ch <= "Z":
        return ord(ch.lower())
    if "0" <= ch <= "9":
        return ord(ch)
    return ord(ch)


class Rfb:
    def __init__(self, port):
        self.s = socket.create_connection((HOST, port), timeout=20)
        self.s.settimeout(20)
        recvn(self.s, 12)
        self.s.sendall(b"RFB 003.008\n")
        n = recvn(self.s, 1)[0]
        types = list(recvn(self.s, n))
        if 1 not in types:
            raise RuntimeError(f"no None auth: {types}")
        self.s.sendall(bytes([1]))
        struct.unpack(">I", recvn(self.s, 4))[0]
        self.s.sendall(bytes([1]))
        self.w, self.h = struct.unpack(">HH", recvn(self.s, 4))
        recvn(self.s, 16)
        nl = struct.unpack(">I", recvn(self.s, 4))[0]
        recvn(self.s, nl)

    def key(self, keysym, down):
        self.s.sendall(struct.pack(">BBHI", 4, 1 if down else 0, 0, keysym))

    def tap(self, keysym, delay=0.05):
        self.key(keysym, True)
        time.sleep(delay)
        self.key(keysym, False)
        time.sleep(delay)

    def type_char(self, ch):
        if ch in SHIFTED:
            self.key(0xFFE1, True)  # Shift_L
            time.sleep(0.03)
            self.tap(keysym_for(ch))
            self.key(0xFFE1, False)
            time.sleep(0.03)
        else:
            self.tap(keysym_for(ch))


def main():
    port = int(sys.argv[1]) if len(sys.argv) > 1 else 5901
    cmd = sys.argv[2] if len(sys.argv) > 2 else ""
    mode = sys.argv[3] if len(sys.argv) > 3 else "winr"
    r = Rfb(port)
    print(f"desktop {r.w}x{r.h} mode={mode}")
    time.sleep(0.8)

    if mode == "start":
        # Win7 开始菜单：点开始按钮 → 搜索框输入 → 回车
        sx, sy = 20, r.h - 20
        print(f"click Start at ({sx},{sy})")
        r.s.sendall(struct.pack(">BBHH", 5, 1, sx, sy))
        time.sleep(0.1)
        r.s.sendall(struct.pack(">BBHH", 5, 0, sx, sy))
        time.sleep(1.5)
    else:
        r.key(0xFFEB, True)
        time.sleep(0.08)
        r.tap(ord("r"))
        r.key(0xFFEB, False)
        time.sleep(1.2)

    for ch in cmd:
        r.type_char(ch)
        time.sleep(0.02)
    time.sleep(0.6)
    r.tap(0xFF0D)
    print("command dispatched:", cmd)
    time.sleep(1.0)
    r.s.close()
    return 0


if __name__ == "__main__":
    sys.exit(main())
