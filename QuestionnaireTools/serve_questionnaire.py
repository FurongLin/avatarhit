"""Serve and save the independent post-experiment questionnaire on loopback."""

import argparse
from contextlib import contextmanager
import csv
from datetime import datetime, timezone
from http import HTTPStatus
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import re
import secrets
import tempfile
from threading import Lock
from urllib.parse import parse_qs, urlencode, urlsplit
from uuid import NAMESPACE_URL, uuid5
import webbrowser


PROJECT_ROOT = Path(__file__).resolve().parent.parent
FORM_FILE = PROJECT_ROOT / "实验后开放问卷.html"
DASHBOARD_TEMPLATE = PROJECT_ROOT / "Assets" / "Resources" / "StudyDashboardTemplate.txt"
DASHBOARD_DATA = re.compile(r'(<script id="dashboard-data" type="application/json">)(.*?)(</script>)', re.DOTALL)
DASHBOARD_SIDECAR_TAG = '<script src="questionnaire_written.js"></script>'
CHOICES_VERSION = "Drone-Comparative-Choices-20261119-v2"
WRITTEN_VERSION = "Drone-Comparative-Written-20261119-v2"
LEGACY_VERSIONS = {
    "TPSHRI14-PC5-RTLX6-Drone-20261119-v1": "2",
    "TPSHRI14-PC5-Drone-20261118-v1": "2",
    "HDI-20261110-v1": "1",
    "SoAS-13-Tapal2017-v1": "1",
}
HEADER = (
    "schema_version,questionnaire_version,participant,session_id,mode,questionnaire_id,"
    "questionnaire_type,condition,run,condition_order,condition_position,question_id,"
    "question_category,question_text,response_type,rating,selected_option,selected_condition,"
    "free_text,started_utc,answered_utc,submitted_utc,reverse_scored,scored_rating,"
    "subscale_mean,condition_id"
).split(",")
REQUIRED_HEADERS = set(HEADER[:22])
FORM_METADATA = (
    "schema_version", "questionnaire_version", "participant", "session_id", "mode", "questionnaire_id",
    "questionnaire_type", "condition", "run", "condition_order", "condition_position", "started_utc", "submitted_utc",
)
CONDITIONS = {"Post-hoc", "During (no feedback)", "During (feedback)"}
CHOICE_CATEGORIES = ("Comparative Control", "Comparative Trust", "Comparative Naturalness", "Comparative Preference")
QUESTIONS = {
    "Q1": ("Comparative Most Preferred", "Which condition did you prefer the most, and why?",
           "你最喜欢哪个条件？为什么？"),
    "Q2": ("Comparative Least Preferred", "Which condition did you prefer the least, and why?",
           "你最不喜欢哪个条件？为什么？"),
    "Q3": ("Comparative Experience", "How did you feel about interacting with the drone across the three conditions?",
           "在三个条件中，你对与无人机交互的整体感受如何？"),
    "Q4": ("Comparative Perceived Control", "Did you feel that you had enough control over the drone's actions? Why or why not?",
           "你觉得自己是否能够充分控制无人机的行为？为什么？"),
    "Q5": ("Comparative Comments", "Was there anything frustrating, confusing, or particularly helpful during the interaction?",
           "交互过程中有没有什么让你感到困惑、沮丧或者特别有帮助的地方？"),
}
MAX_LENGTH = 4000
MAX_BODY_BYTES = 128 * 1024


class FormError(Exception):
    def __init__(self, message, status=HTTPStatus.BAD_REQUEST):
        super().__init__(message)
        self.status = status


def participant_id(value):
    match = re.fullmatch(r"[Pp]?([0-9]{1,10})", value.strip()) if isinstance(value, str) else None
    number = int(match[1]) if match else 0
    if not 1 <= number <= 2147483647:
        raise FormError("Enter the participant number used in the experiment, for example 7 or P07.")
    return f"P{number:02d}"


def now_utc():
    return datetime.now(timezone.utc).isoformat(timespec="milliseconds").replace("+00:00", "Z")


def read_form(path):
    try:
        with path.open(encoding="utf-8-sig", newline="") as source:
            reader = csv.DictReader(source, strict=True)
            columns = set(reader.fieldnames or ())
            if not REQUIRED_HEADERS.issubset(columns) or len(columns) != len(reader.fieldnames):
                return []
            rows = list(reader)
        return rows if all(set(row) == columns and None not in row.values() for row in rows) else []
    except (OSError, UnicodeError, csv.Error):
        return []


def valid_answer(value):
    return (isinstance(value, str) and value.strip()
            and len(value.encode("utf-16-le", "surrogatepass")) <= 2 * MAX_LENGTH
            and not any("\ud800" <= char <= "\udfff" or char == "\x00" for char in value))


def read_timestamp(value):
    try:
        result = datetime.fromisoformat(value.replace("Z", "+00:00"))
        return result.astimezone(timezone.utc) if result.tzinfo is not None else None
    except (AttributeError, ValueError, OverflowError):
        return None


def is_completed_comparison(rows):
    first = rows[0]
    version = first["questionnaire_version"]
    current = version == CHOICES_VERSION
    schema = "2" if current else LEGACY_VERSIONS.get(version)
    if (schema != first["schema_version"] or first["mode"] != "Experiment" or first["questionnaire_type"] != "comparative"
            or first["condition"] != "All conditions" or first["run"] != "0" or first["condition_position"] != "0"
            or not first["questionnaire_id"]
            or not read_timestamp(first["started_utc"]) or not read_timestamp(first["submitted_utc"])):
        return False
    order = first["condition_order"].split(" -> ")
    if len(order) != 3 or set(order) != CONDITIONS:
        return False
    choices = {(f"VR_Q{i}" if current else f"Q{i}"): category for i, category in enumerate(CHOICE_CATEGORIES, 1)}
    ids = set(choices) if current else set(choices) | {"Q5"}
    if len(rows) != len(ids) or {row["question_id"] for row in rows} != ids:
        return False
    for row in rows:
        if any(row[field] != first[field] for field in FORM_METADATA) or not read_timestamp(row["answered_utc"]) or not row["question_text"].strip():
            return False
        identifier = row["question_id"]
        if identifier in choices:
            if (row["question_category"] != choices[identifier] or row["response_type"] != "single_choice"
                    or row["selected_condition"] not in CONDITIONS):
                return False
        elif row["question_category"] != "Comparative Comments" or row["response_type"] != "free_text" or not row["free_text"].strip():
            return False
    return True


def write_atomic(path, write, overwrite=False):
    with tempfile.NamedTemporaryFile(mode="w", encoding="utf-8", newline="",
                                     dir=path.parent, delete=False) as temporary:
        temp_path = Path(temporary.name)
        try:
            write(temporary)
            temporary.flush()
            os.fsync(temporary.fileno())
            temporary.close()
            if overwrite:
                os.replace(temp_path, path)
            elif os.name == "nt":
                os.rename(temp_path, path)
            else:
                os.link(temp_path, path)
        finally:
            temporary.close()
            temp_path.unlink(missing_ok=True)


@contextmanager
def dashboard_lock(path):
    with path.open("a+b") as lock_file:
        if os.name == "nt":
            import msvcrt
            lock_file.seek(0)
            msvcrt.locking(lock_file.fileno(), msvcrt.LK_LOCK, 1)
        else:
            import fcntl
            fcntl.flock(lock_file, fcntl.LOCK_EX)
        yield


class QuestionnaireStore:
    def __init__(self, root):
        self.root = root
        self.directory = root / "Experiment" / "Questionnaires"
        self.analysis = root / "Analysis"
        self.lock = Lock()

    def sessions(self, participant):
        matches = {}
        for path in self.directory.glob("*_comparative_*_questionnaire.csv"):
            rows = read_form(path)
            if len(rows) not in (4, 5):
                continue
            first = rows[0]
            try:
                if participant_id(first["participant"]) != participant:
                    continue
            except FormError:
                continue
            session = first["session_id"]
            if (not re.fullmatch(r"[A-Za-z0-9_-]{1,100}", session)
                    or path.name != f'{session}_comparative_{first["questionnaire_id"]}_questionnaire.csv'
                    or not (self.directory.parent / (session + "_commands.csv")).is_file()
                    or not is_completed_comparison(rows)):
                continue
            matches[session] = {
                "session_id": session,
                "participant": first["participant"],
                "condition_order": first["condition_order"],
                "completed_utc": first["submitted_utc"],
                "submitted": self.form_path(session).is_file(),
            }
        return sorted(matches.values(), key=lambda entry: (read_timestamp(entry["completed_utc"]), entry["session_id"]), reverse=True)

    def form_path(self, session):
        form_id = uuid5(NAMESPACE_URL, WRITTEN_VERSION + ":" + session).hex
        return self.directory / f"{session}_comparative_{form_id}_questionnaire.csv"

    def save(self, body):
        participant = participant_id(body.get("participant"))
        session_id = body.get("session_id")
        session = next((item for item in self.sessions(participant) if item["session_id"] == session_id), None)
        if session is None:
            raise FormError("Select a completed experiment session for this participant.")
        answers = body.get("answers")
        if not isinstance(answers, dict) or answers.keys() != QUESTIONS.keys():
            raise FormError("Please answer all five questions.")
        for key, answer in answers.items():
            if not valid_answer(answer):
                raise FormError(f"Please enter 1 to 4,000 characters for {key}.")

        path = self.form_path(session_id)
        submitted = now_utc()
        parsed_start = read_timestamp(body.get("started_utc"))
        started = (parsed_start.isoformat(timespec="milliseconds").replace("+00:00", "Z")
                   if parsed_start is not None and parsed_start <= read_timestamp(submitted) else submitted)
        common = {
            "schema_version": "2", "questionnaire_version": WRITTEN_VERSION, "participant": session["participant"],
            "session_id": session_id, "mode": "Experiment", "questionnaire_id": path.name.split("_")[-2],
            "questionnaire_type": "comparative", "condition": "All conditions", "run": "0",
            "condition_order": session["condition_order"], "condition_position": "0", "response_type": "free_text",
            "started_utc": started, "answered_utc": submitted, "submitted_utc": submitted,
        }
        rows = [
            dict(common, question_id=key, question_category=category, question_text=english, free_text=answers[key])
            for key, (category, english, _) in QUESTIONS.items()
        ]

        def write_csv(output):
            writer = csv.DictWriter(output, fieldnames=HEADER)
            writer.writeheader()
            writer.writerows(rows)

        with self.lock:
            try:
                write_atomic(path, write_csv)
                previous = False
            except FileExistsError:
                old = read_form(path)
                if (len(old) != len(QUESTIONS)
                        or not all(row["questionnaire_version"] == WRITTEN_VERSION and row["session_id"] == session_id for row in old)
                        or {row["question_id"]: row["free_text"] for row in old} != answers):
                    raise FormError("A written questionnaire is already saved for this session.", HTTPStatus.CONFLICT)
                previous = True
            try:
                dashboard_updated = self.update_dashboard_data()
            except (OSError, UnicodeError) as error:
                print(f"Questionnaire CSV saved, but dashboard data could not be refreshed: {error}")
                dashboard_updated = False
        return {"path": path.relative_to(self.root).as_posix(), "previous": previous,
                "dashboard_updated": dashboard_updated}

    def update_dashboard_data(self):
        self.analysis.mkdir(parents=True, exist_ok=True)
        with dashboard_lock(self.analysis / ".questionnaire_written.lock"):
            self.write_dashboard_data()
            return self.refresh_dashboard_template()

    def write_dashboard_data(self):
        forms = []
        fields = (
            "questionnaire_type", "questionnaire_version", "questionnaire_id", "session_id", "participant",
            "condition", "run", "condition_position", "condition_order", "started_utc", "submitted_utc",
        )
        for path in sorted(self.directory.glob("*_comparative_*_questionnaire.csv")):
            rows = read_form(path)
            if len(rows) != len(QUESTIONS) or {row["question_id"] for row in rows} != QUESTIONS.keys():
                continue
            first = rows[0]
            if first["questionnaire_version"] != WRITTEN_VERSION or any(
                row["response_type"] != "free_text" or not valid_answer(row["free_text"])
                or any(row[key] != first[key] for key in fields)
                or row["question_category"] != QUESTIONS[row["question_id"]][0]
                or row["question_text"] != QUESTIONS[row["question_id"]][1]
                for row in rows
            ):
                continue
            form = {key: first[key] for key in fields}
            answer_keys = ("question_id", "question_category", "question_text", "free_text", "response_type")
            form.update(mode="experiment", source_file=path.relative_to(self.root).as_posix(), answers=[
                dict({key: row[key] for key in answer_keys}, question_text_zh=QUESTIONS[row["question_id"]][2])
                for row in sorted(rows, key=lambda row: row["question_id"])
            ])
            forms.append(form)
        path = self.analysis / "questionnaire_written.js"
        write_atomic(path, lambda output: output.write(
            "window.studyWrittenQuestionnaires = " + json.dumps(forms, ensure_ascii=True) + ";\n"
        ), overwrite=True)

    def refresh_dashboard_template(self):
        path = self.analysis / "condition_dashboard.html"
        if not path.is_file():
            return False
        existing = path.read_text(encoding="utf-8-sig")
        if DASHBOARD_SIDECAR_TAG in existing:
            return True
        match = DASHBOARD_DATA.search(existing)
        if not match:
            return False
        original_data = match.group(2)
        try:
            report = json.loads(original_data)
        except ValueError:
            return False
        if not isinstance(report, dict) or not all(isinstance(report.get(key), list) for key in ("sessions", "trials", "questionnaires")):
            return False
        template = DASHBOARD_TEMPLATE.read_text(encoding="utf-8")
        if DASHBOARD_SIDECAR_TAG not in template or template.count("__DASHBOARD_DATA__") != 1:
            return False
        updated = template.replace("__DASHBOARD_DATA__", original_data)
        write_atomic(path, lambda output: output.write(updated), overwrite=True)
        return True


class QuestionnaireHandler(BaseHTTPRequestHandler):
    def reply(self, status, value, content_type="application/json; charset=utf-8"):
        body = json.dumps(value, ensure_ascii=True).encode("utf-8") if content_type.startswith("application/json") else value
        self.send_response(status)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", "no-store")
        self.send_header("Referrer-Policy", "no-referrer")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.send_header("Content-Security-Policy", "default-src 'none'; style-src 'unsafe-inline'; "
                         "script-src 'unsafe-inline'; connect-src 'self'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'")
        self.end_headers()
        self.wfile.write(body)

    def dispatch(self):
        route = urlsplit(self.path)
        query = parse_qs(route.query)
        token = query.get("token", [""])[0]
        expected_host = self.server.origin.removeprefix("http://")
        if self.headers.get("Host") != expected_host or not secrets.compare_digest(token.encode("utf-8"), self.server.token.encode("utf-8")):
            raise FormError("Open the questionnaire using its launcher.", HTTPStatus.FORBIDDEN)
        if self.command == "GET" and route.path == "/":
            self.reply(HTTPStatus.OK, FORM_FILE.read_bytes(), "text/html; charset=utf-8")
        elif self.command == "GET" and route.path == "/sessions":
            participant = participant_id(query.get("participant", [""])[0])
            self.reply(HTTPStatus.OK, {"participant": participant, "sessions": self.server.store.sessions(participant)})
        elif self.command == "POST" and route.path == "/submit":
            if self.headers.get("Origin") != self.server.origin or self.headers.get_content_type() != "application/json":
                raise FormError("Submit using the open questionnaire page.", HTTPStatus.FORBIDDEN)
            try:
                size = int(self.headers.get("Content-Length", "0"))
                if not 0 < size <= MAX_BODY_BYTES:
                    raise FormError("The submitted answers are too large.")
                body = json.loads(self.rfile.read(size))
                if not isinstance(body, dict):
                    raise ValueError()
            except (UnicodeError, ValueError):
                raise FormError("This submission could not be read. Please try again.") from None
            self.reply(HTTPStatus.OK, self.server.store.save(body))
        else:
            raise FormError("This page was not found.", HTTPStatus.NOT_FOUND)

    def handle_request(self):
        try:
            self.dispatch()
        except FormError as error:
            self.reply(error.status, {"error": str(error)})
        except OSError as error:
            print(f"Questionnaire request could not be completed: {error}")
            self.reply(HTTPStatus.INTERNAL_SERVER_ERROR, {"error": "The questionnaire could not be saved. Please try again."})

    do_GET = do_POST = handle_request

    def log_message(self, *_):
        pass


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--data-root", type=Path, default=PROJECT_ROOT / "ExperimentData",
                        help="ExperimentData root containing Experiment and Analysis")
    parser.add_argument("--no-browser", action="store_true", help="print the local URL without opening it")
    args = parser.parse_args()
    store = QuestionnaireStore(args.data_root.resolve())
    if not FORM_FILE.is_file():
        parser.exit(1, "The questionnaire HTML file is missing.\n")
    if store.directory.is_dir():
        try:
            store.update_dashboard_data()
        except (OSError, UnicodeError) as error:
            print(f"Dashboard data could not be refreshed: {error}")
    with ThreadingHTTPServer(("127.0.0.1", 0), QuestionnaireHandler) as server:
        server.store = store
        server.origin = f"http://127.0.0.1:{server.server_port}"
        server.token = secrets.token_urlsafe(32)
        url = server.origin + "/?" + urlencode({"token": server.token})
        print(f"Questionnaire data: {store.directory}\nLocal page: {url}\n"
              "Keep this window open while filling in the questionnaire. Press Ctrl+C to close.", flush=True)
        if not args.no_browser:
            webbrowser.open(url)
        try:
            server.serve_forever()
        except KeyboardInterrupt:
            pass


if __name__ == "__main__":
    main()
