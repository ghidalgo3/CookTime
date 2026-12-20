# CookTime

CookTime is a recipe management system!
It is composed of:

1. REST API (C# ASP.NET app in `src/CookTime`)
1. Browser application (React SPA in `src/CookTime/client-app`)
1. PostgreSQL schemas and functions for storing and querying recipes (SQL statements in `src/CookTime/Scripts`)

With CookTime you can do things like:

1. Store your recipes in a database
1. Query recipes by name, ingredient, or arbitrary properties
1. Scale recipes by servings
1. Compute a recipe's nutrition facts
1. Track grocery lists of ingredients to make sets of recipes

## Features

### Recipe Index

Search by whatever you want!

![CookTime homepage](docs/media/cooktime_homepage_2026_02_01.png)

### Grocery Lists

Aggregate ingredients into one grocery list!

![CookTime grocery list](docs/media/cooktime_groceries_2026_02_01.png)

### Nutrition Facts

Automatically computed nutrition facts using USDA nutrition data!

![Recipe nutrition facts](docs/media/cooktime_nutrition_2026_02_01.png)

### Recipe scaling

Scale recipes to make more or less servings!

![Recipe scaling and highlighted ingredients](docs/media/cooktime_recipe_instructions_2026_02_01.png)

### Recipe lists

Come up with your own recipe lists, and share them with the world!

![Cooktime lists](docs/media/cooktime_lists_2026_02_01.png)

### Social sign on

No more username and passwords!

![Sign in with Google](docs/media/cooktime_signin_2026_02_01.png)

## Getting started

Assuming [Docker Desktop][Docker Desktop] installed on Linux or macOS,
use the `scripts` directory (found at the root of the repo) contents to get started:

```shell
scripts/server
```

Then open <http://localhost:3000> in a browser!

I recommend using VSCode to develop CookTime, for that you will need to install:

1. [.NET 10](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
1. [Node.js 24](https://nodejs.org/en/download) to match Docker and CI

After dependency changes, run `scripts/update` to rebuild the development
images, then `scripts/server` to start them. Run `scripts/test` against the
local stack. Three tests need at least one recipe in the database.

## Grocery user stories

The [grocery stories](docs/grocery-stories.md) cover shopping, SI unit consolidation and ingredient curation. With CookTime running, install Chromium once with `npx playwright install chromium` in `src/CookTime/client-app`. Run `npm run test:journeys` there to exercise Groceries at all eight layouts, or append `-- --project=320x568` to test the smallest phone.

## MCP server

The API includes an optional [MCP server](docs/mcp.md) for searching, reading,
saving, and deleting recipes. Administrators can grant additional access to curate ingredient relationships and link user-entered ingredients to imported USDA nutrition records. It requires OAuth configuration and defaults to off.

## Releasing CookTime

**Every push to `main` triggers a production release**, including a merged
pull request. No version tag, GitHub release, or manual promotion is required.

1. Open a pull request against `main`. The [CI/CD workflow](.github/workflows/main_kooktime.yml)
   runs lint and TypeScript checks, publishes the React SPA and .NET API
   together, and tests the published app with PostgreSQL and Azurite.
2. Merge when ready to ship. The push runs the checks again. Once both jobs
   pass, GitHub Actions deploys the tested ZIP to the **Production** slot of
   Azure App Service **kooktime** using the configured publish-profile secret.
   The workflow keeps the release artifact for seven days.
3. Check the [workflow run](https://github.com/ghidalgo3/CookTime/actions/workflows/main_kooktime.yml)
   for the merged commit. Verify that `/health` returns `Healthy` on the
   production host and open a recipe to check the client and API together.
   If startup fails, check the App Service logs for migration or storage errors.

The API applies pending SQL scripts from `src/CookTime/Scripts` on startup.
Add a new numbered script for each change. Applied filenames are tracked in
`cooktime.schema_migrations`. Review database compatibility before merging.
To roll back the app, revert the change through a pull request to `main`.
Reverting code leaves applied migrations in place, so plan a corrective
migration if the previous app cannot use the new schema.

To build a release locally without deploying, run
`scripts/publish "$(mktemp -d)"` from the repository root. The script prints
the output directory. Commit both NuGet lockfiles and the npm lockfile when
their dependencies change.

## Blog

The blog is served as static files.
If you add or modify a blog post, you only need to regenerate the static files.
To do that, run the following in the `Blog` directory:

```bash
jekyll build -d ../wwwroot/Blog
```

That will dump new blog contents into the static files directory `wwwroot`.
Commit the changes after you generate the new blog post.

[Docker Desktop]: <https://www.docker.com/products/docker-desktop/>
