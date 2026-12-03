#!/usr/bin/env python3
"""通过 VMware VNC 打开 cmd 并执行命令。

Win+R 的 Super 键不被 VMware VNC 转发，开始菜单直接输路径会被空格截断，
所以走「开始菜单搜索 cmd → 在 cmd 窗口里敲命令」这条稳路。

用法：python vnc-shell.py 5901 "C:\\m4.bat"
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
    if "A" <= ch <= "Z":
        return ord(ch.lower())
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
            self.key(0xFFE1, True)
            time.sleep(0.03)
            self.tap(keysym_for(ch))
            self.key(0xFFE1, False)
            time.sleep(0.03)
        else:
            self.tap(keysym_for(ch))

    def type_text(self, text, gap=0.025):
        for ch in text:
            self.type_char(ch)
            time.sleep(gap)

    def click(self, x, y):
        # 必须先发一次无按键的移动事件，让 WPF 完成 hit-test 和 hover 状态，
        # 否则按下/抬起会作用在旧的 hover 元素上（表现为"点了没反应"或点错目标）
        self.s.sendall(struct.pack(">BBHH", 5, 0, x, y))
        time.sleep(0.18)
        self.s.sendall(struct.pack(">BBHH", 5, 1, x, y))
        time.sleep(0.12)
        self.s.sendall(struct.pack(">BBHH", 5, 0, x, y))
        time.sleep(0.25)


def main():
    port = int(sys.argv[1]) if len(sys.argv) > 1 else 5901
    cmd = sys.argv[2] if len(sys.argv) > 2 else "calc"

    r = Rfb(port)
    print(f"desktop {r.w}x{r.h}")
    time.sleep(0.8)

    # 1. 点开始按钮
    r.click(20, r.h - 20)
    time.sleep(1.6)

    # 2. 搜索 cmd
    r.type_text("cmd")
    time.sleep(1.2)

    # 3. 回车打开 cmd
    r.tap(0xFF0D)
    time.sleep(2.5)

    # 4. 在 cmd 里敲命令
    r.type_text(cmd)
    time.sleep(0.5)
    r.tap(0xFF0D)
    print("dispatched:", cmd)

    time.sleep(1.5)
    r.s.close()
    return 0


if __name__ == "__main__":
    sys.exit(main())
