# Exercises

An exercise is a task for students, written as a small JSON file, that the plugin checks on
request: **Tutorial › Exercises**, open one, work on it in the document and the practice plant,
then **Check**. Each point says ✓ or ✗; for what is not met, the hint the lecturer wrote. Unlike a
lesson, an exercise does not lead step by step. **Save result…** writes a Markdown report to
hand in: the exercise, the document, when it was checked, each point with what was found.

The plugin brings two exercises for the practice plant (`examples/exercises`). A lecturer
writes more and gives students the file; **Open exercise…** reads it.

## The file

```json
{
  // Comments and trailing commas are allowed.
  "title": { "en": "Set the drill spindle", "de": "Die Bohrspindel einstellen" },
  "text": "The task, as the student reads it.",
  "checks": [
    {
      "kind": "plantValue",
      "path": "DV_Drill_spindle/Speed",
      "equals": 1200,
      "tolerance": 0.5,
      "text": "The spindle turns at 1200 in the plant",
      "hint": "Select the variable and use More › Write value…"
    }
  ]
}
```

`title`, `text`, and each check's `text` and `hint` are a string, or one per language
(`{ "en": "…", "de": "…" }`): the plugin's language is taken, else English, else the first.

## Checks

| `kind` | Met when | Needs |
|---|---|---|
| `element` | an element is in the document | `path` |
| `bound` | the element is bound to a variable of a server (Annex A NodeId, a browse path or an alias); with `node`, to that one | `path`, optional `node` (`nsu=…;i=…`) |
| `value` | an attribute of the element in the document has the value | `path`, `equals`, optional `attribute` (default `Value`), `tolerance` |
| `plantValue` | the variable the element is bound to has the value in the plant; read from the server connected | `path`, `equals`, optional `tolerance` |
| `namespace` | the document holds the libraries of a UA namespace | `uri` |
| `checkClean` | Check (the instances against their UA types) finds no error | |

`path` names an element by the end of its path: `ST30_Processing/Speed` is any element named
`Speed` directly below one named `ST30_Processing`, wherever the student put them. `equals` is a
number or a text; numbers are compared within `tolerance`, texts without case.

The check reads the document as it is and the plant as it is now. It trusts what is open:
an exercise file holds its answers, and nothing keeps a student from reading it. It is for
practice and feedback, not for an exam.
