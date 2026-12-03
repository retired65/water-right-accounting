import csv
import json
import urllib.parse
import urllib.request

base_url = "https://idaho.gov"

all_rows = []
offset = 0
batch_size = 1000

while True:
    params = urllib.parse.urlencode({
        "where": "1=1",
        "outFields": "*",
        "outSR": "4326",
        "f": "json",
        "resultOffset": offset,
        "resultRecordCount": batch_size,
    })
    req = urllib.request.Request(
        f"{base_url}?{params}",
        headers={"User-Agent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64)"}
    )
    with urllib.request.urlopen(req) as resp:
        raw_text = resp.read().decode("utf-8", errors="replace")

    if not raw_text.strip().startswith("{"):
        print("Server returned non-JSON response (Status:", resp.status, "):")
        print(raw_text[:500])
        break

    data = json.loads(raw_text)

    if "error" in data:
        print("API Error:", data["error"])
        break

    features = data.get("features", [])
    if not features:
        break

    for f in features:
        row = f["attributes"]
        geom = f.get("geometry", {})
        row["Longitude"] = geom.get("x")
        row["Latitude"] = geom.get("y")
        all_rows.append(row)

    if not data.get("exceededTransferLimit"):
        break
    offset += batch_size

if all_rows:
    headers = list(all_rows[0].keys())
    with open("IDWR_Diversion_Sites.csv", "w", newline="", encoding="utf-8") as f:
        writer = csv.DictWriter(f, fieldnames=headers)
        writer.writeheader()
        writer.writerows(all_rows)
    print(f"Success! Saved {len(all_rows)} rows to IDWR_Diversion_Sites.csv")
else:
    print("No records returned.")
