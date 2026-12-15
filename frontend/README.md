# Frontend

Angular 21 UI for the Agent Control System backend (ASP.NET Core + PostgreSQL).

## Development server

The dev server proxies `/api` to the .NET API (`http://localhost:5099`) using
`proxy.conf.json`, so start the backend first:

```powershell
# repository root
dotnet run
```

Then start the UI:

```bash
npm install
npm start
```

Open `http://localhost:4200/`. The app reloads automatically when you modify
source files. Default login: **admin / admin123**.

Runtime settings (`apiBaseUrl`, `appTitle`) live in `public/config.json` and can
be changed without rebuilding.

This project was generated using [Angular CLI](https://github.com/angular/angular-cli) version 21.2.33.

## Code scaffolding

Angular CLI includes powerful code scaffolding tools. To generate a new component, run:

```bash
ng generate component component-name
```

For a complete list of available schematics (such as `components`, `directives`, or `pipes`), run:

```bash
ng generate --help
```

## Building

To build the project run:

```bash
ng build
```

This will compile your project and store the build artifacts in the `dist/` directory. By default, the production build optimizes your application for performance and speed.

## Running unit tests

To execute unit tests with the [Vitest](https://vitest.dev/) test runner, use the following command:

```bash
ng test
```

## Running end-to-end tests

For end-to-end (e2e) testing, run:

```bash
ng e2e
```

Angular CLI does not come with an end-to-end testing framework by default. You can choose one that suits your needs.

## Additional Resources

For more information on using the Angular CLI, including detailed command references, visit the [Angular CLI Overview and Command Reference](https://angular.dev/tools/cli) page.
