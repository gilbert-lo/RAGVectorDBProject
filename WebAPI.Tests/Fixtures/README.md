# Test fixtures

`splitter-parity.json` holds chunks produced by the real LangChain.js
`RecursiveCharacterTextSplitter` (from the frontend's former dependency
`@langchain/textsplitters`), with the same separators the app uses.
`SplitterParityTests` checks that the C# port produces identical chunks and line numbers.

It was generated once by a Node script that ran LangChain's splitter over:

- the text of the two sample `.docx` files (extracted with mammoth),
- some synthetic edge cases (runs of newlines, very long words, leading whitespace, Unicode),

each at chunk size / overlap 500/75, 200/0, 1000/200 and 100/50.

The frontend no longer depends on LangChain, so this file is the reference from now on.
Don't regenerate it unless you deliberately want to change the splitting behaviour.
