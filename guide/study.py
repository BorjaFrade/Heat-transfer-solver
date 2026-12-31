import csv, json, subprocess

heat = "app/cli/bin/Release/net10.0/heat"
case = json.load(open("plate.json"))
right = case["drawing"]["outline"]["path"][1]["parts"][0]["condition"]

for h in (10, 50, 200, 1000, 2000):
    right["h"] = h
    json.dump(case, open("trial.json", "w"))
    subprocess.run([heat, "run", "trial.json", "--out", "trial",
                    "--steady", "--csv"], check=True)
    last = list(csv.DictReader(open("trial/probes.csv")))[-1]
    print(h, last)
