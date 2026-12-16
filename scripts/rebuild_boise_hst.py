import os, re, sys, csv, glob, shutil
from datetime import date
from pypdf import PdfReader

pdf_root, output_root, template_year = sys.argv[1], sys.argv[2], sys.argv[3]

# Exact 8-digit station IDs matching BOIA2005.HST & basins\boise_wd63\basin.json
REACH_STATIONS = {
    1: "13185000", 2: "13186000", 3: "13190500", 4: "13194100",
    5: "13200000", 6: "13202000", 7: "13203600", 8: "13205642",
    9: "13206000", 10: "13210050", 11: "13210810", 12: "13212550",
    13: "13213000",
}
RESERVOIR_STATIONS = {1: "13190000", 2: "13194000", 3: "13201500", 4: "13203550"}

DIV_NAME_TO_STN = {
    "LUCKY PEAK NURSERY": "13201050", "USFS NURSERY": "13201050",
    "FISH AND GAME FL": "13201990", "FISH AND GAME FLOW": "13201990",
    "USBR FLOW": "13201991",
    "PENITENTIARY": "13202995", "NEW YORK": "13203000",
    "SURPRIS VY/MICRN": "13203527", "SHAKESPEARE": "13203715",
    "RIDENBAUGH": "13203760", "BUBB": "13204005",
    "HERRICK": "13204015", "MEEVES": "13204020",
    "ROSSI MILL": "13204060", "RIVER RUN": "13204070",
    "BOISE CITY": "13204190", "UNITED WATER": "13204200", "VEOLIA": "13204200", "SUEZ WATER": "13204200", "VEOLIA WATER": "13204200",
    "SETTLERS": "13205515", "DAVIS": "13205517", "FAIRVIEW ACRES": "13205517",
    "BOISE CITY PARKS": "13205613", "ANN MORRISON": "13205613",
    "THURMAN MILL": "13205622", "FARMERS UNION": "13205640",
    "BOISE VALLEY": "13205641", "CAPITOL VIEW": "13205643",
    "NEW DRY CREEK": "13206090", "NEW UNION": "13206092",
    "LEMP": "13206205", "WARM SPRINGS": "13206220",
    "GRAHAM-GILBERT": "13206260", "BALLENTYNE": "13206265",
    "CONWAY-HAMMING": "13206270", "EAGLE ISLAND PAR": "13206274", "EAGLE ISLAND PARK": "13206274",
    "THOMAS AIKEN": "13206290", "MACE-CATLIN": "13206292", "MACE-MACE": "13206295",
    "HART-DAVIS": "13208450", "MIDDLETON": "13208710",
    "BARBER": "13208738", "SEVEN SUCKERS": "13208740",
    "PHYLLIS": "13209480", "EUREKA #1": "13209482",
    "LITTLE PIONEER": "13209630", "CANYON COUNTY": "13209990",
    "CALDWELL HIGHLIN": "13210005", "CALDWELL HIGHLINE": "13210005",
    "RIVERSIDE": "13210984", "SEBREE": "13210992",
    "CAMPBELL": "13210993", "SIEBENBERG": "13210994",
    "SHIPLEY": "13211001", "WAGNER": "13211003",
    "SIMPLOT": "13211603", "EUREKA #2": "13211725",
    "UPPER CENTER POI": "13211735", "UPPER CENTER POINT": "13211735",
    "MCMANUS AND TEAT": "13211745", "MCMANUS AND TEATER": "13211745",
    "LOWER CENTER POI": "13211825", "LOWER CENTER POINT": "13211825",
    "BOWMAN AND SWISH": "13212548", "BOWMAN AND SWISHER": "13212548",
    "BAXTER": "13212645", "ANDREWS": "13212832",
    "MAMMON": "13212896", "HAAS": "13212938",
    "PARMA": "13212954", "ISLAND HIGHLINE": "13212966",
    "CRAWFORTH": "13212992", "MCCONNEL ISLAND": "13212994",
}

for wy in range(2015, 2027):
    yr_dir = os.path.join(output_root, str(wy))
    hst = []
    with open(os.path.join(yr_dir, f"boise_{wy}_reaches.csv"), encoding="utf-8") as f:
        for row in csv.DictReader(f):
            dt = date.fromisoformat(row["Date"])
            jd = f"{dt.year}{dt.timetuple().tm_yday:03d}"
            sid = REACH_STATIONS[int(row["ReachId"])]
            hst.append(f"{sid}F{jd}{float(row['ActualFlowCfs']):7.1f}")
    with open(os.path.join(yr_dir, f"boise_{wy}_reservoirs.csv"), encoding="utf-8") as f:
        for row in csv.DictReader(f):
            dt = date.fromisoformat(row["Date"])
            jd = f"{dt.year}{dt.timetuple().tm_yday:03d}"
            sid = RESERVOIR_STATIONS[int(row["ReservoirId"])]
            hst.append(f"{sid}R{jd}{float(row['CurrContentAf']):7.1f}")
    with open(os.path.join(yr_dir, f"boise_{wy}_diversions.csv"), encoding="utf-8") as f:
        for row in csv.DictReader(f):
            nm = row["DiversionName"].strip().upper()
            sid = DIV_NAME_TO_STN.get(nm)
            if sid:
                dt = date.fromisoformat(row["Date"])
                jd = f"{dt.year}{dt.timetuple().tm_yday:03d}"
                hst.append(f"{sid}D{jd}{float(row['TotalDivnCfs']):7.1f}")
    hst_path = os.path.join(yr_dir, f"BOIA{wy}.HST")
    with open(hst_path, "w", encoding="utf-8") as f:
        f.write("\n".join(sorted(set(hst))) + "\n")
    print(f"WY {wy}: {len(set(hst))} .HST records ({os.path.getsize(hst_path):,} bytes)")

