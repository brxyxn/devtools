// "mermaid": syntax colours for Mermaid diagram source in Monaco (the Mermaid Editor's source editor).
//
// Monarch is Monaco's declarative tokenizer: a state machine of [regex, token] rules, one line at a time. It only
// colours; whether the source is valid is decided by mermaid.js itself, which also reports the error line.
//
// Token names reuse the theme's rules in codeEditor.js (prefix match), with the mockup's colours: `keyword…` the
// header, direction and statements; `variable…` node ids (the key colour); `string…` labels and message text;
// `number…` edge labels; `delimiter…` arrows and brackets; `comment…` %% comments and %%{init}%% directives.

let registered = false;

const HEADERS = [
  'flowchart-elk', 'flowchart', 'graph', 'sequenceDiagram', 'classDiagram-v2', 'classDiagram', 'stateDiagram-v2', 'stateDiagram',
  'erDiagram', 'gantt', 'pie', 'journey', 'gitGraph', 'mindmap', 'timeline', 'quadrantChart', 'requirementDiagram', 'C4Context',
  'C4Container', 'C4Component', 'C4Dynamic', 'C4Deployment', 'sankey-beta', 'sankey', 'xychart-beta', 'xychart', 'block-beta', 'block',
  'packet-beta', 'packet', 'architecture-beta', 'kanban', 'radar-beta', 'treemap-beta',
];

const STATEMENTS = [
  'subgraph', 'end', 'direction', 'classDef', 'class', 'style', 'linkStyle', 'click', 'participant', 'actor', 'activate',
  'deactivate', 'Note', 'note', 'loop', 'alt', 'else', 'opt', 'par', 'and', 'rect', 'critical', 'break', 'autonumber', 'title',
  'section', 'dateFormat', 'axisFormat', 'excludes', 'includes', 'todayMarker', 'state', 'over', 'as', 'accTitle', 'accDescr',
];

export function registerMermaid(monaco) {
  if (registered) return;
  registered = true;

  monaco.languages.register({ id: 'mermaid', extensions: ['.mmd', '.mermaid'], aliases: ['Mermaid'] });
  monaco.languages.setLanguageConfiguration('mermaid', {
    comments: { lineComment: '%%' },
    brackets: [['[', ']'], ['(', ')'], ['{', '}']],
    autoClosingPairs: [
      { open: '[', close: ']' },
      { open: '(', close: ')' },
      { open: '{', close: '}' },
      { open: '"', close: '"' },
    ],
  });
  monaco.languages.setMonarchTokensProvider('mermaid', {
    headers: HEADERS,
    statements: STATEMENTS,
    defaultToken: '',
    tokenizer: {
      root: [
        [/%%\{/, { token: 'comment.directive', next: '@directive' }],
        [/%%.*$/, 'comment'],
        [/^---\s*$/, { token: 'comment.frontmatter', next: '@frontmatter' }],
        [/\b(TD|TB|BT|RL|LR)\b/, 'keyword'],
        [/[A-Za-z][\w-]*/, { cases: { '@headers': 'keyword', '@statements': 'keyword', '@default': 'variable' } }],
        [/"[^"]*"/, 'string'],
        // Edge labels: -->|Yes| and -- Yes -->.
        [/\|[^|]*\|/, 'number.label'],
        [/(--\s+)([^->][^-]*?)(\s+-->)/, ['delimiter', 'number.label', 'delimiter']],
        // ER cardinalities (||--o{, }|..|{) before node shapes, so their braces are not taken for a shape.
        [/[}|o]{1,2}(?:--|\.\.)[|o{]{1,2}/, 'delimiter.arrow'],
        // Message, transition and task text after a colon.
        [/:::?/, 'delimiter'],
        [/:.*$/, 'string'],
        [/[[({]+/, { token: 'delimiter.bracket', next: '@shape' }],
        [/[-=.<>ox*+]{2,}|[;,&~]/, 'delimiter'],
        [/\d+(?:\.\d+)?/, 'number'],
      ],
      // The label inside a node shape: A[Cart], B{Signed in?}, G[(Orders DB)].
      shape: [
        [/"[^"]*"/, 'string'],
        [/[\])}]+/, { token: 'delimiter.bracket', next: '@pop' }],
        [/[^\])}"]+/, 'string'],
      ],
      directive: [
        [/\}%%/, { token: 'comment.directive', next: '@pop' }],
        [/./, 'comment.directive'],
      ],
      frontmatter: [
        [/^---\s*$/, { token: 'comment.frontmatter', next: '@pop' }],
        [/.*$/, 'comment.frontmatter'],
      ],
    },
  });
}
