-- One preparation per purchase. Quantities describe all outputs of one purchased item.
CREATE TABLE IF NOT EXISTS cooktime.ingredient_relationships (
    purchase_id uuid PRIMARY KEY REFERENCES cooktime.ingredients(id) ON DELETE RESTRICT,
    preparation text NOT NULL CHECK (length(trim(preparation)) BETWEEN 1 AND 120),
    estimated boolean NOT NULL,
    revision uuid NOT NULL DEFAULT gen_random_uuid()
);

CREATE TABLE IF NOT EXISTS cooktime.ingredient_yields (
    purchase_id uuid NOT NULL REFERENCES cooktime.ingredient_relationships(purchase_id) ON DELETE CASCADE,
    ingredient_id uuid PRIMARY KEY REFERENCES cooktime.ingredients(id) ON DELETE RESTRICT,
    quantity double precision NOT NULL CHECK (quantity > 0 AND quantity < 'Infinity'::float8),
    unit cooktime.unit NOT NULL,
    CHECK (purchase_id <> ingredient_id)
);
CREATE INDEX IF NOT EXISTS ingredient_yields_purchase ON cooktime.ingredient_yields(purchase_id);

-- Historical snapshots survive removal of the live rule or its ingredients.
CREATE TABLE IF NOT EXISTS cooktime.ingredient_relationship_history (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    purchase_id uuid NOT NULL,
    changed_at timestamptz NOT NULL DEFAULT now(),
    changed_by uuid NOT NULL,
    revision uuid NOT NULL,
    relationship jsonb
);
