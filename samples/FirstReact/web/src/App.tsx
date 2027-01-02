import { memo, type ReactElement } from "react";
import { OahuMount, useOahuList, useOahuState, useOahuText } from "@oahu/react";
import { CounterViewModel } from "./generated/CounterViewModel.js";
import type { Mark } from "./generated/Mark.js";

/** The page: the screen C# mounted and named as the root. */
export function App(): ReactElement {
  return (
    <OahuMount provider={CounterViewModel} fallback={<p>No screen is mounted.</p>}>
      {(model) => <Counter model={model} />}
    </OahuMount>
  );
}

function Counter({ model }: { readonly model: CounterViewModel }): ReactElement {
  const count = useOahuState(model.count);
  const marks = useOahuList(model.marks);
  return (
    <main>
      <h1>Counter</h1>
      <p className="count" data-testid="count">
        {count}
      </p>
      <div className="row">
        <button onClick={model.increment}>Increment</button>
        <button onClick={model.reset}>Reset</button>
      </div>

      <h2>Marks</h2>
      <form
        className="row"
        onSubmit={(event) => {
          event.preventDefault();
          model.addMark();
        }}
      >
        {/* The view model settles each edit: it takes the spaces from the label's start and refuses a long one. */}
        <input type="text" aria-label="Label" placeholder="Label" {...useOahuText(model.label)} />
        <button type="submit">Add mark</button>
      </form>
      <ul data-testid="marks">
        {marks.map((mark) => (
          <MarkRow key={mark.key} mark={mark} remove={model.removeMark} />
        ))}
      </ul>
    </main>
  );
}

// A row draws again only when its own mark changed: a mark a batch left alone is the same object.
const MarkRow = memo(function MarkRow(props: {
  readonly mark: Mark;
  readonly remove: (key: string) => void;
}): ReactElement {
  const { mark, remove } = props;
  return (
    <li data-key={mark.key}>
      <span>
        {mark.label} at {mark.count}
      </span>
      <button
        aria-label={`Remove ${mark.label}`}
        onClick={() => {
          remove(mark.key);
        }}
      >
        Remove
      </button>
    </li>
  );
});
