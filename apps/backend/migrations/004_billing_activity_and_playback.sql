BEGIN;

CREATE SCHEMA billing;
CREATE SCHEMA activity;
CREATE SCHEMA playback;

CREATE TABLE billing.subscriptions (
    account_id uuid PRIMARY KEY REFERENCES identity.accounts (id) ON DELETE RESTRICT,
    provider text NOT NULL,
    provider_customer_id text,
    provider_subscription_id text,
    status text NOT NULL CHECK (status IN ('pending', 'active', 'past_due', 'cancel_at_period_end', 'expired')),
    paid_through_at timestamptz,
    updated_at timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UNIQUE (provider, provider_subscription_id),
    CHECK (status NOT IN ('active', 'cancel_at_period_end') OR paid_through_at IS NOT NULL)
);

CREATE TABLE billing.payment_events (
    id uuid PRIMARY KEY,
    provider text NOT NULL,
    provider_event_id text NOT NULL,
    event_type text NOT NULL,
    provider_object_id text NOT NULL,
    received_at timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
    processed_at timestamptz,
    outcome text,
    UNIQUE (provider, provider_event_id)
);
CREATE INDEX payment_events_object_idx
    ON billing.payment_events (provider, provider_object_id, received_at DESC, id DESC);

CREATE TABLE activity.progress (
    profile_id uuid NOT NULL REFERENCES identity.profiles (id) ON DELETE RESTRICT,
    movie_id uuid NOT NULL REFERENCES catalog.movies (id) ON DELETE RESTRICT,
    position_ms bigint NOT NULL CHECK (position_ms >= 0),
    playback_epoch bigint NOT NULL CHECK (playback_epoch >= 0),
    report_seq bigint NOT NULL CHECK (report_seq >= 0),
    reported_at timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
    completed_at timestamptz,
    PRIMARY KEY (profile_id, movie_id)
);
CREATE INDEX progress_continue_watching_idx ON activity.progress (profile_id, reported_at DESC, movie_id DESC)
    WHERE completed_at IS NULL;

CREATE TABLE activity.my_list (
    profile_id uuid NOT NULL REFERENCES identity.profiles (id) ON DELETE RESTRICT,
    movie_id uuid NOT NULL REFERENCES catalog.movies (id) ON DELETE RESTRICT,
    added_at timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
    PRIMARY KEY (profile_id, movie_id)
);
CREATE INDEX my_list_pagination_idx ON activity.my_list (profile_id, added_at DESC, movie_id DESC);

CREATE SEQUENCE playback.session_epoch AS bigint;

COMMIT;
