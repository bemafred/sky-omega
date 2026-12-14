import gdb
inf = gdb.selected_inferior()
def u64(addr):
    return int.from_bytes(inf.read_memory(addr, 8).tobytes(), "little")
for th in inf.threads():
    th.switch()
    f = gdb.newest_frame()
    pc = int(f.read_register("pc")); fp = int(f.read_register("x29")); lr = int(f.read_register("x30")) & 0xFFFFFFFFFFFF
    print(f"=== thread LWP {th.ptid[1]} {th.name}")
    def sym(a):
        s = gdb.execute(f"info symbol {a:#x}", to_string=True).strip()
        return s if "No symbol" not in s else f"{a:#x} ?"
    print("  pc", sym(pc)); print("  lr", sym(lr))
    for i in range(30):
        if fp == 0: break
        try:
            nfp = u64(fp); ret = u64(fp + 8) & 0xFFFFFFFFFFFF
        except Exception as e:
            print("  stop:", e); break
        if ret == 0: break
        print("  ", sym(ret))
        if nfp <= fp: break
        fp = nfp
