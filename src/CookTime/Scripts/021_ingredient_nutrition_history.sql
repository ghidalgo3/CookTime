-- Keep the before/after IDs even when a catalog entry or user is later removed.
CREATE TABLE IF NOT EXISTS cooktime.ingredient_nutrition_history (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    ingredient_id uuid NOT NULL,
    previous_facts_id uuid,
    nutrition_facts_id uuid,
    changed_by uuid NOT NULL,
    changed_at timestamptz NOT NULL DEFAULT now(),
    CHECK (previous_facts_id IS DISTINCT FROM nutrition_facts_id)
);
CREATE INDEX IF NOT EXISTS idx_ingredient_nutrition_history_ingredient
    ON cooktime.ingredient_nutrition_history(ingredient_id, id DESC);

-- Include the observed link in the same snapshot as the rest of the edit form.
CREATE OR REPLACE FUNCTION cooktime.get_ingredients_unified()
RETURNS jsonb AS $$
BEGIN
    RETURN (
        SELECT COALESCE(jsonb_agg(
            jsonb_build_object(
                'ingredientId', i.id,
                'expectedNutritionFactsId', i.nutrition_facts_id,
                'ingredientNames', i.name,
                'expectedUnitMass', COALESCE(i.expected_unit_mass_kg, 0.1)::text,
                'ndbNumber', COALESCE((nf.source_ids->>'ndbNumber')::integer, 0),
                'gtinUpc', COALESCE(nf.source_ids->>'gtinUpc', ''),
                'countRegex', COALESCE(nf.count_regex, ''),
                'nutritionDescription', COALESCE(nf.nutrition_data->>'description', ''),
                'usage', COALESCE(usage_counts.usage_count, 0),
                'hasNutrition', (i.nutrition_facts_id IS NOT NULL)
            )
            ORDER BY i.name
        ), '[]'::jsonb)
        FROM cooktime.ingredients i
        LEFT JOIN cooktime.nutrition_facts nf ON nf.id = i.nutrition_facts_id
        LEFT JOIN (
            SELECT ingredient_id, COUNT(*)::bigint as usage_count
            FROM cooktime.ingredient_requirements
            GROUP BY ingredient_id
        ) usage_counts ON usage_counts.ingredient_id = i.id
    );
END;
$$ LANGUAGE plpgsql;
