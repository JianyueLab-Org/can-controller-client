import re, sys, json, os, glob
SRC = r"G:/vatSys/source-code/vatSys/vatsys"  # vatSys 反编译源码（只读）
def init_body(text):
    i = text.find("private void InitializeComponent()")
    if i < 0: return ""
    j = text.find("{", i); depth = 0
    for k in range(j, len(text)):
        if text[k] == "{": depth += 1
        elif text[k] == "}":
            depth -= 1
            if depth == 0: return text[j+1:k]
    return text[j+1:]
def parse(path):
    body = init_body(open(path, encoding="utf-8").read())
    ctrls = {}; order = []
    root = {"name": "$root", "type": "Form", "children": [], "props": {}}
    def get(n):
        if n not in ctrls:
            ctrls[n] = {"name": n, "type": "?", "children": [], "props": {}}
        return ctrls[n]
    for raw in body.split(";"):
        s = " ".join(raw.split())
        m = re.match(r'this\.(\w+) = new ([\w.]+)\(', s)
        if m and "." not in m.group(1):
            c = get(m.group(1)); c["type"] = m.group(2).split(".")[-1]; order.append(m.group(1)); continue
        m = re.match(r'(this|base)(?:\.(\w+))?\.Controls\.Add\(this\.(\w+)(?:, (\d+), (\d+))?\)', s)
        if m:
            parent = root if m.group(2) is None else get(m.group(2))
            parent["children"].append(m.group(3))
            if m.group(4): get(m.group(3))["props"]["Cell"] = f"{m.group(4)},{m.group(5)}"
            continue
        m = re.match(r'this\.(\w+)\.Set(Column|Row)Span\(this\.(\w+), (\d+)\)', s)
        if m:
            get(m.group(3))["props"][m.group(2)+"Span"] = m.group(4); continue
        m = re.match(r'this\.(\w+)\.(Column|Row)Styles\.Add\(new System\.Windows\.Forms\.(?:Column|Row)Style\((.*)\)\)', s)
        if m:
            get(m.group(1))["props"].setdefault(m.group(2)+"Styles", []).append(m.group(3).replace("System.Windows.Forms.SizeType.","")); continue
        m = re.match(r'(?:this|base)(?:\.(\w+))?\.(\w+) = (.+)$', s)
        if m:
            tgt = root if m.group(1) is None else get(m.group(1))
            prop, val = m.group(2), m.group(3)
            if prop in ("Location","Size","ClientSize","Text","Dock","Visible","Anchor","Checked","Multiline","ReadOnly","Font","FlowDirection","Enabled","Width","AutoSize","TextAlign","Minimum","Maximum","Value","Orientation","View","ColumnCount","RowCount","MaxLength","SelectedIndex","DropDownStyle","CharacterCasing","Padding","Margin"):
                v = re.sub(r'new System\.Drawing\.(Point|Size)\((\-?\d+), (\-?\d+)\)', r'\2,\3', val)
                tgt["props"][prop] = v
            continue
        m = re.match(r'this\.(\w+)\.(Items|Columns|DropDownItems|TabPages)\.AddRange\((.*)\)$', s)
        if m:
            items = re.findall(r'"([^"]*)"', m.group(3)) or re.findall(r'this\.(\w+)', m.group(3))
            get(m.group(1))["props"][m.group(2)] = items
    return root, ctrls
def dump(c, ctrls, ind=0, out=None):
    p = c["props"]
    keep = {k: v for k, v in p.items() if k in ("Cell","ColumnSpan","RowSpan","ColumnStyles","RowStyles","ColumnCount","RowCount","Location","Size","ClientSize","Text","Dock","Visible","Checked","Multiline","Items","Columns","TabPages","FlowDirection","ReadOnly","Minimum","Maximum","Value")}
    out.append("  "*ind + f'{c["type"]} {c["name"]} ' + " ".join(f"{k}={v}" for k,v in keep.items()))
    for ch in c["children"]:
        if ch in ctrls: dump(ctrls[ch], ctrls, ind+1, out)
if __name__ == "__main__":
    for f in sys.argv[1:]:
        root, ctrls = parse(os.path.join(SRC, f))
        out = []; dump(root, ctrls, 0, out)
        # columns' header text
        for n,c in ctrls.items():
            if c["type"]=="ColumnHeader": out.append(f'  col {n} Text={c["props"].get("Text")} Width={c["props"].get("Width")}')
        print(f"===== {f}"); print("\n".join(out))
