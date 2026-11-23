import gzip, os, re, shutil, subprocess, sys

src, dst = sys.argv[1], sys.argv[2]
html = open(src, encoding="utf-8").read()
js = open(os.path.join(os.path.dirname(src), "stlink.js"), encoding="utf-8").read()
tag = '<script src="stlink.js"></script>'
assert tag in html
html = html.replace(tag, "<script>\n" + js + "\n</script>")
node = shutil.which("node")
if node:
    for k, js in enumerate(re.findall(r"<script>(.*?)</script>", html, re.S)):
        tmp = dst + f".check{k}.js"
        open(tmp, "w", encoding="utf-8").write(js)
        r = subprocess.run([node, "--check", tmp], capture_output=True, text=True)
        os.remove(tmp)
        if r.returncode:
            sys.exit("arayuz betiginde sozdizimi hatasi: " + r.stderr)
data = gzip.compress(html.encode("utf-8"), compresslevel=9, mtime=0)
rows = [", ".join(f"0x{b:02x}" for b in data[i:i + 16]) for i in range(0, len(data), 16)]
with open(dst, "w", newline="\n") as f:
    f.write("#ifndef UI_BLOB_H\n#define UI_BLOB_H\n#include <stdint.h>\n")
    f.write(f"static const uint8_t ui_gz[{len(data)}] __attribute__((aligned(4))) = {{\n  ")
    f.write(",\n  ".join(rows))
    f.write("\n};\n#endif\n")
print(f"arayuz: {len(data)} bayt (gzip)")
