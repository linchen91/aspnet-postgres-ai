"""Extract the largest usable data table from a Power BI (.pbix) file.

Used by DataAnalysisService for .pbix uploads; mirrors the Python reference
app's _read_pbix_table() (pbixray, skip auto-generated date tables, largest
table wins) and prints the rows as a JSON array for the ASP.NET backend.
"""
import sys


def main() -> None:
    if len(sys.argv) < 2:
        sys.stderr.write("usage: pbix_extract.py <file.pbix>")
        raise SystemExit(1)

    try:
        sys.stdout.reconfigure(encoding="utf-8")
        sys.stderr.reconfigure(encoding="utf-8")
    except Exception:
        pass

    try:
        from pbixray import PBIXRay

        path = sys.argv[1]
        model = PBIXRay(path)
        tables = [
            t for t in model.tables
            if not str(t).startswith(("DateTableTemplate", "LocalDateTable"))
        ]
        if not tables:
            raise ValueError(f"No usable data tables found in {path}")

        _, df = max(
            ((t, model.get_table(t)) for t in tables),
            key=lambda pair: len(pair[1]),
        )
        sys.stdout.write(
            df.to_json(
                orient="records",
                force_ascii=False,
                date_format="iso",
                default_handler=str,
            )
        )
    except Exception as exc:  # noqa: BLE001 - report the clean message to the API
        sys.stderr.write(str(exc) or exc.__class__.__name__)
        raise SystemExit(1)


if __name__ == "__main__":
    main()
