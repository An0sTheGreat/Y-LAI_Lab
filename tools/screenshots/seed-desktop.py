"""Seeds a sample Agent Orchestrator data folder for --screenshots. Usage: python seed-desktop.py <data folder> <project folder> <engine root>
The project folder gets a PROJECT.md; a sibling "landing-page" folder without one is made for the PROJECT.md start screen."""
import json, sys, time, uuid
from datetime import datetime, timedelta, timezone
from pathlib import Path
from PIL import Image, ImageDraw

data, project, engine = Path(sys.argv[1]), Path(sys.argv[2]), Path(sys.argv[3])
sys.path.insert(0, str(engine))
import memory, knowledge  # noqa: E402

now = datetime.now(timezone.utc).astimezone()
iso = lambda d: d.isoformat()

# ---- the project folder the Code conversation works in
project.mkdir(parents=True, exist_ok=True)
(project / "index.html").write_text("<!doctype html>\n<title>Weather</title>\n<div id=\"today\"></div>\n<script src=\"weather.js\"></script>\n")
(project / "weather.js").write_text("const CACHE_MS = 10 * 60 * 1000;\nexport async function forecast(city) {\n  const r = await fetch(`/api/forecast?city=${city}`);\n  return r.json();\n}\n")
(project / "style.css").write_text("body { font-family: system-ui; background: #101418; color: #e8eef2; }\n")
(project / "README.md").write_text("# weather-app\n\nA small weather dashboard: today's card and a 7-day chart.\n")
(project / "PROJECT.md").write_text("# Weather dashboard\n\n## Goal\nA one-page weather dashboard: today's card and a 7-day chart.\n\n"
                                    "## Work items\n1. Page skeleton\n2. Forecast fetch (Open-Meteo, cached ten minutes)\n3. Today card\n4. 7-day chart\n")
landing = project.parent / "landing-page"  # no PROJECT.md: the Code view's start screen
landing.mkdir(parents=True, exist_ok=True)
(landing / "index.html").write_text("<!doctype html>\n<title>Launch</title>\n<h1>Coming soon</h1>\n")

# ---- conversations
conv = data / "conversations"
conv.mkdir(parents=True, exist_ok=True)

def save(kind, folder, title, messages, minutes_ago, worker="implementer", todo=None):
    cid = uuid.uuid4().hex
    t = now - timedelta(minutes=minutes_ago)
    msgs = [{"role": r, "content": c, "time": iso(t + timedelta(seconds=20 * i)), **({"stats": "38 tok/s"} if r == "assistant" else {})}
            for i, (r, c) in enumerate(messages)]
    doc = {"id": cid, "title": title, "kind": kind, "folder": folder, "worker": worker, "messages": msgs,
           "folders": [{"path": folder, "access": "write"}] if folder else [],
           "created": t.isoformat(), "updated": (t + timedelta(minutes=2)).isoformat(), "archived": False,
           **({"todo": [{"text": x, "state": s} for x, s in todo]} if todo else {})}
    (conv / f"{cid}.json").write_text(json.dumps(doc, indent=2), encoding="utf-8")
    return cid

answer = """## Picking a weather API

For a small dashboard you want **free**, **no-key** access and an hourly forecast. Three good options:

1. **Open-Meteo**: free, no API key, hourly and daily forecasts.
2. **MET Norway**: free, needs a `User-Agent` header, very accurate in Europe.
3. **OpenWeatherMap**: generous free tier, key required.

| API | Key needed | Forecast range | Rate limit |
| --- | --- | --- | --- |
| Open-Meteo | No | 16 days | 10,000 / day |
| MET Norway | No | 9 days | 20 / sec |
| OpenWeatherMap | Yes | 8 days | 1,000 / day |

### A first fetch

```python
import requests

def forecast(lat: float, lon: float) -> dict:
    url = "https://api.open-meteo.com/v1/forecast"
    params = {"latitude": lat, "longitude": lon, "daily": "temperature_2m_max,temperature_2m_min"}
    return requests.get(url, params=params, timeout=10).json()
```

> Cache each reply for ten minutes: the forecast changes slowly, and your dashboard stays fast.

Want me to sketch the 7-day chart next?"""

chat1 = save("chat", "", "Picking a weather API", [
    ("user", "Which free weather API should I use for a small dashboard? Compare a few."),
    ("assistant", answer)], 30, worker="planner")
save("chat", "", "Regex for ISO dates", [
    ("user", "A regex that matches ISO dates like 2026-11-29?"),
    ("assistant", "`^\\d{4}-\\d{2}-\\d{2}$` matches the shape; check the month and day ranges in code.")], 60 * 26)
save("chat", "", "Plan the dashboard launch", [
    ("user", "Help me get the weather dashboard ready to launch this week. Make a to-do list and work through it."),
    ("assistant", "Here's the plan; I'll tick items off as we go.\n\n"
                  "The **domain** is pointed at the host and **HTTPS** is on. Next I'm writing the launch post: a short intro, "
                  "a screenshot of the 7-day chart and a link to the source.\n\n"
                  "> Draft title: *A tiny weather dashboard you can run anywhere*")], 45, worker="planner",
    todo=[("Point the domain at the host", "done"), ("Turn on HTTPS", "done"), ("Write the launch post", "doing"),
          ("Check the page on a phone", ""), ("Share the link", "")])
save("chat", "", "Sourdough timing", [
    ("user", "How long should sourdough proof overnight in the fridge?"),
    ("assistant", "Usually **12 to 16 hours** at 4 °C. Look for a dough that has grown by about half.")], 60 * 50)
code = save("code", str(project), "Add the 7-day forecast chart", [
    ("user", "Add a 7-day forecast chart to the weather dashboard, under today's card."),
    ("assistant", "I'll add `chart.js` beside `weather.js` and draw the daily highs and lows as two lines.\n\n"
                  "- `weather.js`: `forecast()` now returns seven days\n- `chart.js`: new, draws the chart on a `<canvas>`\n- `index.html`: a canvas under `#today`\n\n"
                  "The fetch test passes (4 of 4). Open `index.html` to see the chart.")], 10)
# the README's hero picture: a picture made on this PC, in the reply (MainWindow.Screenshots.cs "hero-desktop")
SPLASH_PROMPT = "Snowy alpine village at blue hour, warm glowing windows, winding river, pink and violet sunset over jagged peaks, digital painting"
(data / "images").mkdir(parents=True, exist_ok=True)
splash = data / "images" / "splash-art.png"  # PNG: the Images page's gallery lists PNGs; the newest, so it is on the stage
Image.open(Path(__file__).parent / "demo-splash.jpg").save(splash)
splash.with_suffix(".json").write_text(json.dumps({"Prompt": SPLASH_PROMPT, "Steps": 8, "Width": 1536, "Height": 1024, "Seed": 996093226}), encoding="utf-8")
hero = save("chat", "", "Splash art for the dashboard", [
    ("user", "Make splash art for the weather dashboard: a snowy alpine village at blue hour, warm windows, a sunset over the peaks."),
    ("assistant", "Here's the splash art, painted on this PC's GPU in 26 s. Nothing left your machine.\n\n"
                  "Want a daytime version for the light theme too?")], 3, worker="planner")
doc = json.loads((conv / f"{hero}.json").read_text(encoding="utf-8"))
doc["messages"][1]["images"] = [str(splash)]
(conv / f"{hero}.json").write_text(json.dumps(doc, indent=2), encoding="utf-8")
(data / "sidebar.json").write_text(json.dumps({"groups": [], "items": [code, chat1, hero]}), encoding="utf-8")

# ---- memory and knowledge
learn = data / "learning"
learn.mkdir(parents=True, exist_ok=True)
m = memory.Memory(learn)
for kind, text, reason in [
        ("fact", "Works on a weather dashboard project", ""),
        ("preference", "Prefers Python for scripts", ""),
        ("preference", "Likes short answers with a code example", ""),
        ("decision", "Uses Open-Meteo for forecasts", "free and needs no API key"),
        ("fact", "Uses a dark theme in every editor", ""),
        ("wording", "Keep it simple, ship it, then polish.", "")]:
    item = m.add(kind, text, reason)
m.set_off(item, True)  # one item turned off: listed, dimmed, never given to a model
m.close()
(learn / "feeds.json").write_text(json.dumps([
    {"url": "https://feeds.bbci.co.uk/news/world/rss.xml", "title": "BBC News - World"},
    {"url": "https://news.ycombinator.com/rss", "title": "Hacker News"}], indent=2), encoding="utf-8")
kb = knowledge.Knowledge(learn)
claims = [
    ("BBC News - World", "https://www.bbc.co.uk/news/world-0001", "Coastal cities expand flood defences ahead of winter storms",
     "Several port cities are raising sea walls and adding pumping stations after a record autumn tide.", 1),
    ("Hacker News", "https://news.ycombinator.com/item?id=1000001", "Show HN: A tiny weather dashboard in 200 lines of JavaScript",
     "", 2),
    ("BBC News - World", "https://www.bbc.co.uk/news/world-0002", "Rail link between two capitals reopens after five-year rebuild",
     "The upgraded line cuts the journey time by almost an hour, operators say.", 3),
    ("Hacker News", "https://news.ycombinator.com/item?id=1000002", "Running small language models on a laptop GPU",
     "", 5),
    ("BBC News - World", "https://www.bbc.co.uk/news/world-0003", "Scientists map deep-sea coral reef off the Atlantic coast",
     "The reef stretches for more than 300 km and was surveyed with underwater robots.", 7),
    ("Hacker News", "https://news.ycombinator.com/item?id=1000003", "SQLite full-text search is more capable than you think", "", 8),
]
for source, link, title, summary, hours in claims:
    published = (now - timedelta(hours=hours)).astimezone(timezone.utc).isoformat(timespec="seconds")
    kb.add(source, link, title, f"{title}: {summary}" if summary else title, published, "feed", time.time())
kb.close()

# ---- user skills
for key, name, desc in [("release-notes", "release-notes", "Write release notes from the commits since the last tag."),
                        ("weather-check", "weather-check", "Check the dashboard's forecast against Open-Meteo's for one city.")]:
    (data / "skills" / key).mkdir(parents=True, exist_ok=True)
    (data / "skills" / key / "SKILL.md").write_text(f"---\nname: {name}\ndescription: {desc}\n---\n\n# {name}\n\n{desc}\n", encoding="utf-8")

# ---- generated pictures for the Images page
images = data / "images"
images.mkdir(parents=True, exist_ok=True)
def scene(path, top, bottom, sun, hills, prompt, age):
    w = h = 768
    img = Image.new("RGB", (w, h))
    d = ImageDraw.Draw(img)
    for y in range(h):
        f = y / h
        d.line([(0, y), (w, y)], fill=tuple(int(top[i] + (bottom[i] - top[i]) * f) for i in range(3)))
    d.ellipse([sun[0] - 70, sun[1] - 70, sun[0] + 70, sun[1] + 70], fill=sun[2])
    for k, (base, colour) in enumerate(hills):
        pts = [(x, base + int(60 * __import__("math").sin(x / (90 + 40 * k) + k))) for x in range(0, w + 8, 8)]
        d.polygon(pts + [(w, h), (0, h)], fill=colour)
    img.save(path)
    Path(path).with_suffix(".json").write_text(json.dumps({"Prompt": prompt, "Steps": 8, "Width": w, "Height": h}), encoding="utf-8")
    t = time.time() - age
    import os; os.utime(path, (t, t))
scene(images / "sunset-hills.png", (40, 30, 90), (250, 140, 80), (520, 430, (255, 210, 120)),
      [(520, (70, 40, 80)), (600, (40, 25, 55))], "Rolling hills at sunset, warm light, painterly", 60)
scene(images / "alpine-lake.png", (120, 180, 230), (220, 235, 245), (180, 160, (255, 250, 220)),
      [(450, (90, 110, 140)), (560, (50, 90, 80)), (650, (40, 80, 120))], "Alpine lake under a clear sky, morning", 600)
scene(images / "desert-dunes.png", (250, 200, 140), (255, 235, 200), (600, 200, (255, 245, 210)),
      [(500, (220, 160, 90)), (600, (200, 130, 70))], "Desert dunes at noon, soft shadows", 1200)
scene(images / "night-city.png", (10, 15, 40), (40, 50, 90), (150, 150, (235, 235, 210)),
      [(560, (25, 30, 55)), (640, (15, 18, 35))], "Quiet city skyline at night, full moon", 1800)
scene(images / "forest-mist.png", (170, 190, 180), (230, 235, 225), (400, 250, (245, 245, 235)),
      [(480, (90, 120, 100)), (560, (60, 95, 75)), (640, (35, 70, 50))], "Misty pine forest, layered ridges", 2400)

(data / "settings.json").write_text(json.dumps({"RolesMigrated": True, "ImageGen": {"Prompt": SPLASH_PROMPT, "Width": 1536, "Height": 1024}}), encoding="utf-8")
print("seeded", data)
