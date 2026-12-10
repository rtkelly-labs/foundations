[% if use_design_system %]import { PageTitle, ThemeProvider } from '@rtkelly-labs/design-system';

export function App() {
  return (
    <ThemeProvider defaultLevel="midnight">
      <main>
        <PageTitle subtitle="Generated from rtkelly-labs/foundations">[[ project_name ]]</PageTitle>
      </main>
    </ThemeProvider>
  );
}
[% else %]export function App() {
  return (
    <main>
      <h1>[[ project_name ]]</h1>
    </main>
  );
}
[% endif %]