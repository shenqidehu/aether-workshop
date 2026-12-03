#!/usr/bin/env python3
"""通过 VMware VNC 通道抓取客户机原始帧并注入登录。

用法：
    python vnc-shot.py 5901 out.png          # 仅抓帧
    python vnc-shot.py 5901 out.png login 123456   # 抓帧 → 点密码框 → 输密码
"""
import socket
import struct
import sys
import time

from PIL import Image

HOST = "127.0.0.1"


def recvn(sock, n):
    buf = b""
    while len(buf) < n:
        chunk = sock.recv(n - len(buf))
        if not chunk:
            raise EOFError("connection closed")
        buf += chunk
    return buf


class Rfb:
    def __init__(self, port):
        self.s = socket.create_connection((HOST, port), timeout=20)
        self.s.settimeout(20)
        ver = recvn(self.s, 12)
        print("server:", ver.decode(errors="replace").strip())
        self.s.sendall(b"RFB 003.008\n")
        count = recvn(self.s, 1)[0]
        types = list(recvn(self.s, count))
        if 1 not in types:
            raise RuntimeError(f"no None auth: {types}")
        self.s.sendall(bytes([1]))
        result = struct.unpack(">I", recvn(self.s, 4))[0]
        if result != 0:
            raise RuntimeError(f"auth failed {result}")
        self.s.sendall(bytes([1]))  # shared
        self.w, self.h = struct.unpack(">HH", recvn(self.s, 4))
        recvn(self.s, 16)
        nl = struct.unpack(">I", recvn(self.s, 4))[0]
        self.name = recvn(self.s, nl).decode(errors="replace")
        print(f"desktop {self.w}x{self.h} name={self.name!r}")
        # 32bpp RGB888 little-endian
        pf = struct.pack(">BBBBHHHBBBxxx", 32, 24, 0, 1, 255, 255, 255, 16, 8, 0)
        self.s.sendall(struct.pack(">Bxxx", 0) + pf)

    def frame(self):
        self.s.sendall(struct.pack(">BBHHHH", 3, 0, 0, 0, self.w, self.h))
        while True:
            t = recvn(self.s, 1)[0]
            if t == 0:
                break
            if t == 1:  # SetColourMapEntries
                recvn(self.s, 3)
                n = struct.unpack(">H", recvn(self.s, 2))[0]
                recvn(self.s, n * 6)
            elif t == 2:  # Bell
                continue
            elif t == 3:  # ServerCutText
                recvn(self.s, 3)
                n = struct.unpack(">I", recvn(self.s, 4))[0]
                recvn(self.s, n)
            else:
                raise RuntimeError(f"unexpected msg {t}")
        recvn(self.s, 1)
        nrect = struct.unpack(">H", recvn(self.s, 2))[0]
        img = Image.new("RGB", (self.w, self.h))
        for _ in range(nrect):
            x, y, w, h = struct.unpack(">HHHH", recvn(self.s, 8))
            enc = struct.unpack(">i", recvn(self.s, 4))[0]
            if enc != 0:
                raise RuntimeError(f"unsupported encoding {enc}")
            data = recvn(self.s, w * h * 4)
            img.paste(Image.frombytes("RGB", (w, h), data, "raw", "BGRX"), (x, y))
        return img

    def key(self, keysym, down):
        self.s.sendall(struct.pack(">BBHI", 4, 1 if down else 0, 0, keysym))

    def type_text(self, text):
        for ch in text:
            self.key(ord(ch), True)
            time.sleep(0.05)
            self.key(ord(ch), False)
            time.sleep(0.05)

    def click(self, x, y):
        self.s.sendall(struct.pack(">BBHH", 5, 1, x, y))
        time.sleep(0.08)
        self.s.sendall(struct.pack(">BBHH", 5, 0, x, y))
        time.sleep(0.15)

    def close(self):
        self.s.close()


def main():
    port = int(sys.argv[1]) if len(sys.argv) > 1 else 5901
    out = sys.argv[2] if len(sys.argv) > 2 else "vnc-frame.png"
    mode = sys.argv[3] if len(sys.argv) > 3 else "shot"
    password = sys.argv[4] if len(sys.argv) > 4 else "123456"

    r = Rfb(port)
    img = r.frame()
    img.save(out)
    print("frame saved:", out, img.size)

    if mode == "login":
        # Win7 登录界面：密码框水平居中，纵向约 69.5% 处（实测 1024x624 → y=434）
        cx = int(sys.argv[5]) if len(sys.argv) > 5 else r.w // 2
        cy = int(sys.argv[6]) if len(sys.argv) > 6 else int(r.h * 0.695)
        print(f"click password field at ({cx},{cy})")
        r.click(cx, cy)
        time.sleep(0.6)
        r.type_text(password)
        time.sleep(0.4)
        r.key(0xFF0D, True)
        time.sleep(0.1)
        r.key(0xFF0D, False)
        print("password submitted")
        time.sleep(12)
        img2 = r.frame()
        out2 = out.replace(".png", "-after.png")
        img2.save(out2)
        print("after frame:", out2)

    r.close()
    return 0


if __name__ == "__main__":
    sys.exit(main())
