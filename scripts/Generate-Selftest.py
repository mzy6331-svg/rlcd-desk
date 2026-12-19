"""Recreate the 400x300 monochrome self-test screen (Pillow, Windows CJK font)."""
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont

root = Path(__file__).resolve().parent.parent
im = Image.new('1', (400, 300), 1)
d = ImageDraw.Draw(im)
font = 'C:/Windows/Fonts/msyh.ttc'
def text(x, y, value, size=16):
    d.text((x, y), value, font=ImageFont.truetype(font, size), fill=0)
d.rounded_rectangle((4, 4, 395, 295), radius=10, outline=0, width=2)
text(20, 15, 'RLCD 桌面助手 · 硬件自检', 23)
text(20, 50, 'ESP32-S3-RLCD-4.2 / 400 × 300', 16)
d.line((16, 80, 383, 80), fill=0, width=1)
text(20, 95, 'GPIO18 按键：播放短提示音')
text(20, 124, 'BOOT 按键：切换黑白棋盘格')
text(20, 153, '麦克风、温湿度：查看电脑端日志')
text(20, 187, '此页为自检画面，尚未连接电脑', 15)
for i in range(12):
    d.rectangle((20+i*30, 225, 49+i*30, 252), fill=i%2, outline=0)
text(20, 266, '检查边框完整、文字方向与黑白显示', 14)
target = root/'firmware/main/selftest.bin'
target.write_bytes(bytes(b ^ 255 for b in im.tobytes()))  # wire convention: 1=black
im.save(root/'.local/hardware-selftest.png')
assert target.stat().st_size == 15000

im = Image.new('1', (400, 300), 1)
d = ImageDraw.Draw(im)
d.rounded_rectangle((4, 4, 395, 295), radius=10, outline=0, width=2)
text(23, 22, 'RLCD 桌面助手', 27)
text(23, 66, 'USB / Wi-Fi · 等待电脑', 20)
d.line((23, 108, 375, 108), fill=0)
text(23, 130, '请启动电脑助手，检查 USB 或网络', 18)
text(23, 169, '连接成功后自动显示实时画面', 18)
text(23, 226, '断线时显示此页，避免保留过期数据', 15)
text(23, 260, '0.3.0 · USB / Wi-Fi 显示', 14)
(root/'firmware/main/usb_waiting.bin').write_bytes(bytes(b ^ 255 for b in im.tobytes()))
im.save(root/'.local/usb-waiting.png')

im = Image.new('1', (400, 300), 1); d = ImageDraw.Draw(im)
d.rounded_rectangle((4, 4, 395, 295), radius=10, outline=0, width=2)
text(22, 22, 'USB 语音 · 录音测试', 25)
text(22, 83, '按住 KEY，说话 3–5 秒', 22)
text(22, 128, '松开后结束；BOOT 取消', 20)
text(22, 192, '只检查音量和传输，不保存录音', 17)
text(22, 230, '本次测试不调用云端服务', 17)
(root/'.local/voice-test.bin').write_bytes(bytes(b ^ 255 for b in im.tobytes()))
