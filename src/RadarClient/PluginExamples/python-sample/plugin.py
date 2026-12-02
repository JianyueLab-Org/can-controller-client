from canradar import Plugin

app = Plugin()


@app.on("ready")
def register_menu(_):
    app.call("ui.menu", parent="ToolsMenu", title="Python 航班统计", action="show-traffic")


@app.on("ui.action")
def show_traffic(event):
    if event.get("action") != "show-traffic":
        return
    traffic = app.call("traffic.list")
    window = app.call("ui.window", title="航班统计", width=260, height=150)
    app.call("ui.create", parent=window["content"], type="TextBlock",
             properties={"text": f"当前共有 {len(traffic)} 架航班"})


app.run()
