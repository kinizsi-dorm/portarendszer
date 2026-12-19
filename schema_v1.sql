-- =====================================================================
-- Jantar access control v1 - SQLite schema (migration 1)
-- SQLite >= 3.38, WAL mode, owned only by the backend service.
-- Every connection: PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;
-- Timestamps: TEXT 'YYYY-MM-DD HH:MM:SS' server local time. Dates: 'YYYY-MM-DD'.
-- Business rules (card type per use, one open visit per card, VISITOR needs
-- a host) are enforced by the API and the UI, not by the database.
-- =====================================================================

PRAGMA journal_mode = WAL;
PRAGMA foreign_keys = ON;

-- ---------------------------------------------------------------------
-- Hardware
-- ---------------------------------------------------------------------
CREATE TABLE controllers (
    id                INTEGER PRIMARY KEY,
    address           INTEGER NOT NULL UNIQUE,
    name              TEXT    NOT NULL,
    apb               INTEGER NOT NULL DEFAULT 0 CHECK (apb IN (0,1)),      -- global anti-passback
    enabled           INTEGER NOT NULL DEFAULT 1 CHECK (enabled IN (0,1)),
    download_pending  INTEGER NOT NULL DEFAULT 0 CHECK (download_pending IN (0,1))
);

CREATE TABLE readers (
    id             INTEGER PRIMARY KEY,
    controller_id  INTEGER NOT NULL REFERENCES controllers(id) ON DELETE CASCADE,
    number         INTEGER NOT NULL,                  -- reader = door number on the controller
    name           TEXT    NOT NULL,
    gate           TEXT    CHECK (gate IN ('F','L')),
    direction      TEXT    NOT NULL CHECK (direction IN ('ENTRY','EXIT','PASS')),
    UNIQUE (controller_id, number)
);

-- ---------------------------------------------------------------------
-- Access levels: group byte per controller
-- ---------------------------------------------------------------------
CREATE TABLE access_levels (
    code   TEXT    PRIMARY KEY,                       -- ALL, F_ONLY, L_ONLY, NONE
    sort   INTEGER NOT NULL
);

CREATE TABLE access_groups (
    access         TEXT    NOT NULL REFERENCES access_levels(code) ON DELETE CASCADE,
    controller_id  INTEGER NOT NULL REFERENCES controllers(id)     ON DELETE CASCADE,
    group_no       INTEGER NOT NULL,
    PRIMARY KEY (access, controller_id)
);

-- ---------------------------------------------------------------------
-- Cards (ADMIN). No personal data. Deleted when broken or lost.
-- ---------------------------------------------------------------------
CREATE TABLE cards (
    id          INTEGER PRIMARY KEY,
    number      INTEGER NOT NULL UNIQUE CHECK (number BETWEEN 1 AND 16777215),  -- RFID code, written to the controllers
    code        TEXT,                                 -- 4-digit code printed on the card, shown in the UI
    type        TEXT    NOT NULL CHECK (type IN ('PERMANENT','TEMPORARY')),
    access      TEXT    NOT NULL DEFAULT 'ALL' REFERENCES access_levels(code),
    created_at  TEXT    NOT NULL DEFAULT (datetime('now','localtime'))
);

-- ---------------------------------------------------------------------
-- Residents (ADMIN edits; PORTA reads and sets or lifts the visitor ban).
-- Linked to a card by card_id; nothing of the resident is written to the controllers.
-- ---------------------------------------------------------------------
CREATE TABLE residents (
    id          INTEGER PRIMARY KEY,
    name        TEXT    NOT NULL,
    room        TEXT    NOT NULL,
    card_id     INTEGER UNIQUE REFERENCES cards(id) ON DELETE SET NULL,
    photo       BLOB,                                 -- JPEG, max 400 x 400 px, <= 150 KB (scaled in the browser)
    note        TEXT,
    ban_until   TEXT,                                 -- date; may not receive visitors until then (warning only)
    ban_note    TEXT,
    created_at  TEXT    NOT NULL DEFAULT (datetime('now','localtime')),
    updated_at  TEXT    NOT NULL DEFAULT (datetime('now','localtime'))
);
CREATE INDEX ix_residents_room ON residents(room);
CREATE INDEX ix_residents_name ON residents(name);

-- ---------------------------------------------------------------------
-- Visits (FrontDESK form). One row per check-in.
-- ---------------------------------------------------------------------
CREATE TABLE visits (
    id           INTEGER PRIMARY KEY,
    category     TEXT    NOT NULL CHECK (category IN ('VISITOR','SERVICE')),
    card_id      INTEGER REFERENCES cards(id) ON DELETE SET NULL,
    name         TEXT    NOT NULL,                    -- visitor or service worker
    host_id      INTEGER REFERENCES residents(id) ON DELETE SET NULL,   -- VISITOR only
    visit_type   TEXT    CHECK (visit_type IN ('DAY','NIGHT')),         -- VISITOR only
    arrival      TEXT    NOT NULL,
    departure    TEXT    NOT NULL,                    -- validity end; its date goes to the controllers
    note         TEXT,
    in_by        INTEGER REFERENCES users(id) ON DELETE SET NULL,
    out_at       TEXT,                                -- NULL = card still out
    out_by       INTEGER REFERENCES users(id) ON DELETE SET NULL
);
CREATE INDEX ix_visits_open    ON visits(card_id) WHERE out_at IS NULL;
CREATE INDEX ix_visits_arrival ON visits(arrival);
CREATE INDEX ix_visits_host    ON visits(host_id, arrival);

-- ---------------------------------------------------------------------
-- Users
-- ---------------------------------------------------------------------
CREATE TABLE users (
    id             INTEGER PRIMARY KEY,
    username       TEXT    NOT NULL UNIQUE COLLATE NOCASE,
    name           TEXT    NOT NULL,
    password_hash  TEXT    NOT NULL,
    role           TEXT    NOT NULL CHECK (role IN ('ADMIN','PORTA')),
    lang           TEXT    NOT NULL DEFAULT 'en' CHECK (lang IN ('en','hu')),
    active         INTEGER NOT NULL DEFAULT 1 CHECK (active IN (0,1)),
    created_at     TEXT    NOT NULL DEFAULT (datetime('now','localtime'))
);

-- ---------------------------------------------------------------------
-- Access events. Raw values always kept; links and name resolved at ingest.
-- ---------------------------------------------------------------------
CREATE TABLE events (
    id           INTEGER PRIMARY KEY,
    time         TEXT    NOT NULL,                    -- controller time
    received     TEXT    NOT NULL DEFAULT (datetime('now','localtime')),
    ctrl         INTEGER NOT NULL,                    -- controller address
    reader       INTEGER NOT NULL,
    code         INTEGER NOT NULL,
    card_number  INTEGER NOT NULL,
    card_id      INTEGER REFERENCES cards(id)     ON DELETE SET NULL,
    resident_id  INTEGER REFERENCES residents(id) ON DELETE SET NULL,
    visit_id     INTEGER REFERENCES visits(id)    ON DELETE SET NULL,
    card_code    TEXT,                                -- snapshot at ingest (4-digit code)
    name         TEXT,                                -- snapshot at ingest (resident or visitor name)
    UNIQUE (ctrl, time, reader, code, card_number)
);
CREATE INDEX ix_events_time     ON events(time);
CREATE INDEX ix_events_card     ON events(card_number, time);
CREATE INDEX ix_events_resident ON events(resident_id, time);
CREATE INDEX ix_events_visit    ON events(visit_id);

-- ---------------------------------------------------------------------
-- Audit: business log of user and system actions (passages are in events)
-- ---------------------------------------------------------------------
CREATE TABLE audit (
    id           INTEGER PRIMARY KEY,
    time         TEXT    NOT NULL DEFAULT (datetime('now','localtime')),
    user_id      INTEGER REFERENCES users(id) ON DELETE SET NULL,   -- NULL = the service itself
    user_name    TEXT,                                -- snapshot
    action       TEXT    NOT NULL,                    -- action code, section 6 of the development spec
    card_code    TEXT,                                -- snapshot, when a card is involved
    card_number  INTEGER,                             -- RFID number, when a card is involved
    person       TEXT,                                -- resident or visitor name snapshot
    place        TEXT,                                -- reader, gate or controller name
    details      TEXT,                                -- short free text (old -> new values, error text)
    ok           INTEGER NOT NULL DEFAULT 1 CHECK (ok IN (0,1))
);
CREATE INDEX ix_audit_time ON audit(time);

-- ---------------------------------------------------------------------
-- Settings
-- ---------------------------------------------------------------------
CREATE TABLE settings (
    key    TEXT PRIMARY KEY,
    value  TEXT NOT NULL
);

CREATE TRIGGER trg_residents_updated AFTER UPDATE ON residents
BEGIN UPDATE residents SET updated_at = datetime('now','localtime') WHERE id = NEW.id; END;

-- ---------------------------------------------------------------------
-- Views
-- ---------------------------------------------------------------------
-- FrontDESK card dropdown
CREATE VIEW v_free_cards AS
SELECT c.id, c.code, c.number FROM cards c
WHERE c.type = 'TEMPORARY'
  AND NOT EXISTS (SELECT 1 FROM visits v WHERE v.card_id = c.id AND v.out_at IS NULL)
ORDER BY c.code, c.number;

-- One row per card and controller: the values for the card table of a full download
-- (the 13-byte name field of the controller record is always written as zeros)
CREATE VIEW v_card_records AS
SELECT c.number, ctl.address AS ctrl,
       CASE WHEN c.type = 'PERMANENT' OR v.id IS NOT NULL THEN g.group_no ELSE n.group_no END AS group_no,
       CASE WHEN v.id IS NOT NULL THEN 128 ELSE 0 END AS flags,
       CASE WHEN v.id IS NOT NULL THEN date(v.departure) END AS expiry
FROM cards c
CROSS JOIN controllers ctl
JOIN access_groups g ON g.access = c.access AND g.controller_id = ctl.id
JOIN access_groups n ON n.access = 'NONE'   AND n.controller_id = ctl.id
LEFT JOIN visits v    ON v.card_id = c.id AND v.out_at IS NULL
WHERE ctl.enabled = 1;

-- Admin Log page: passages (events) and actions (audit) in one list
CREATE VIEW v_log AS
SELECT 'event' AS source, e.time, NULL AS user_name, 'EVENT_' || e.code AS action,
       e.card_code, e.card_number, e.name AS person,
       COALESCE(rd.name, 'Controller ' || e.ctrl || ' reader ' || e.reader) AS place,
       NULL AS details, CASE WHEN e.code IN (1,2,3) THEN 1 ELSE 0 END AS ok
FROM events e
LEFT JOIN controllers ct ON ct.address = e.ctrl
LEFT JOIN readers rd     ON rd.controller_id = ct.id AND rd.number = e.reader
UNION ALL
SELECT 'audit', a.time, a.user_name, a.action, a.card_code, a.card_number, a.person, a.place, a.details, a.ok
FROM audit a;

-- ---------------------------------------------------------------------
-- Seed data
-- ---------------------------------------------------------------------
INSERT INTO controllers (id, address, name, apb) VALUES
 (1, 1, 'F gate', 1),
 (2, 2, 'L gate', 1),
 (3, 3, 'Key pickup', 0);

INSERT INTO readers (controller_id, number, name, gate, direction) VALUES
 (1, 1, 'F gate - IN',  'F', 'ENTRY'),
 (1, 2, 'F gate - OUT', 'F', 'EXIT'),
 (2, 2, 'L gate - IN',  'L', 'ENTRY'),
 (2, 1, 'L gate - OUT', 'L', 'EXIT'),
 (3, 1, 'Key pickup',   NULL, 'PASS');

INSERT INTO access_levels (code, sort) VALUES ('ALL',1), ('F_ONLY',2), ('L_ONLY',3), ('NONE',4);

INSERT INTO access_groups (access, controller_id, group_no) VALUES
 ('ALL',1,1),    ('ALL',2,1),    ('ALL',3,1),
 ('F_ONLY',1,1), ('F_ONLY',2,2), ('F_ONLY',3,1),
 ('L_ONLY',1,2), ('L_ONLY',2,1), ('L_ONLY',3,1),
 ('NONE',1,2),   ('NONE',2,2),   ('NONE',3,2);

INSERT INTO settings (key, value) VALUES
 ('serial_port',      'COM1'),
 ('clock_sync_s',     '300'),
 ('backup_time',      '02:30'),
 ('backup_keep_days', '30'),
 ('backup_dir',       'C:\ProgramData\JantarAC\Backup'),
 ('visit_days',       '1'),
 ('ban_months',       '1'),
 ('host_stats_days',  '30'),
 ('enroll_reader',    '3/1'),
 ('log_level',        '3');

PRAGMA user_version = 1;
