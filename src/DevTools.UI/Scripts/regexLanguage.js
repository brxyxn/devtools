// "dotnet-regex": syntax colours for .NET regular expressions in Monaco (the Regex Checker's pattern editor).
//
// Monarch is Monaco's declarative tokenizer: a state machine of [regex, token] rules, one line at a time. It only
// colours; whether the pattern is valid is decided by the real engine on the server (System.Text.RegularExpressions),
// which also reports the error position.
//
// Token names reuse the theme's rules in codeEditor.js (prefix match): `keyword…` groups and constructs, `string…`
// character classes, `number…` quantifiers, `escape.regex` escapes, `delimiter…` anchors and alternation,
// `comment…` (?#…) comments — the mockup's colours for the same parts.

let registered = false;

export function registerDotnetRegex(monaco) {
  if (registered) return;
  registered = true;

  monaco.languages.register({ id: 'dotnet-regex' });
  monaco.languages.setLanguageConfiguration('dotnet-regex', {
    brackets: [['(', ')'], ['[', ']'], ['{', '}']],
    // Extend/shrink selection and "go to matching brace" work on groups and classes.
    autoClosingPairs: [],
  });
  monaco.languages.setMonarchTokensProvider('dotnet-regex', {
    defaultToken: '',
    tokenizer: {
      root: [
        [/\(\?#[^)]*\)?/, 'comment.regex'],
        // Escapes: \p{L}, \k<name>, \x41, A, \cA, \d, \b, \1 …
        [/\\(?:[pP]\{[^}]*\}|k<[^>]*>|k'[^']*'|x[0-9a-fA-F]{2}|u[0-9a-fA-F]{4}|c[A-Za-z]|\d+|.)/, 'escape.regex'],
        [/\[\^?\]?/, { token: 'string.class.regex', next: '@charClass' }],
        // Group openers: (?<name>…), (?'name'…), (?<a-b>…), (?:…), lookarounds, atomic, inline options, conditionals.
        [/\(\?(?:<(?![=!])[^>]*>|'[^']*'|<[=!]|[:=!>]|[imnsx-]+:?|\()?/, 'keyword.group.regex'],
        [/[()]/, 'keyword.group.regex'],
        [/(?:[*+?]|\{\d+(?:,\d*)?\})\??/, 'number.quantifier.regex'],
        [/[\^$|.]/, 'delimiter.anchor.regex'],
      ],
      charClass: [
        [/\\(?:[pP]\{[^}]*\}|x[0-9a-fA-F]{2}|u[0-9a-fA-F]{4}|.)/, 'escape.regex'],
        // Class subtraction: [a-z-[aeiou]]
        [/-\[\^?/, { token: 'string.class.regex', next: '@push' }],
        [/\]/, { token: 'string.class.regex', next: '@pop' }],
        [/[^\\\]-]+|-/, 'string.class.regex'],
      ],
    },
  });
}
