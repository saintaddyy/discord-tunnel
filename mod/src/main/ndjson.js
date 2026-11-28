'use strict';

/**
 * Splits a byte stream into newline-delimited lines (UTF-8). A trailing '\r' is dropped.
 * push() throws RangeError when one line grows beyond maxBytes; the caller then drops the connection.
 */
function createLineSplitter(onLine, maxBytes = 65536) {
  let parts = [];
  let size = 0;
  return {
    push(chunk) {
      let start = 0;
      for (;;) {
        const nl = chunk.indexOf(10, start);
        if (nl < 0) break;
        const piece = chunk.subarray(start, nl);
        if (size + piece.length > maxBytes) { parts = []; size = 0; throw new RangeError('line too long'); }
        const line = Buffer.concat([...parts, piece]).toString('utf8');
        parts = []; size = 0;
        start = nl + 1;
        onLine(line.endsWith('\r') ? line.slice(0, -1) : line);
      }
      const rest = chunk.subarray(start);
      if (rest.length) {
        if (size + rest.length > maxBytes) { parts = []; size = 0; throw new RangeError('line too long'); }
        parts.push(Buffer.from(rest));
        size += rest.length;
      }
    },
  };
}

module.exports = { createLineSplitter };
