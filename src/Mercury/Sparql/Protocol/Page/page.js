// Mercury's own page: the store's status, and a place to ask it. It asks the address it came from, and nothing else.
// What the store holds is shown as text, never as HTML: a store holds what others wrote.
'use strict';

const at = id => document.getElementById(id);
const count = n => n.toLocaleString();

function size(bytes) {
  const units = ['B', 'KB', 'MB', 'GB', 'TB'];
  let unit = 0;
  while (bytes >= 1024 && unit < units.length - 1) { bytes /= 1024; unit++; }
  return (unit === 0 ? bytes : bytes.toFixed(bytes < 10 ? 1 : 0)) + ' ' + units[unit];
}

function lasted(since) {
  const minutes = Math.floor((Date.now() - Date.parse(since)) / 60000);
  if (minutes < 1) return 'just started';
  if (minutes < 60) return `up ${minutes} min`;
  if (minutes < 60 * 48) return `up ${Math.floor(minutes / 60)} h ${minutes % 60} min`;
  return `up ${Math.floor(minutes / 1440)} days`;
}

function element(name, text, className) {
  const made = document.createElement(name);
  if (text !== undefined) made.textContent = text;
  if (className) made.className = className;
  return made;
}

async function showStatus() {
  let status;
  try {
    const response = await fetch('status', { cache: 'no-store' });
    if (!response.ok) throw new Error(`${response.status} ${response.statusText}`);
    status = await response.json();
  } catch (failure) {
    at('state').textContent = `The store does not answer: ${failure.message}`;
    at('state').className = 'down';
    return;
  }

  const [server, commit] = status.server.split('+');
  document.title = `Mercury ${status.store}`;
  at('store').textContent = status.store;
  at('state').className = '';
  at('state').textContent =
    `${status.profile} store · ${status.updates ? 'takes updates' : 'read-only'} · ${lasted(status.started)}`;
  // The quads are what a query returns. A store holds more than that when quads were deleted: their entries stay.
  const more = status.held - status.quads;
  at('quads').textContent = count(status.quads);
  at('quadsline').textContent = more <= 0 ? 'quads'
    : status.profile === 'Cognitive' ? `quads · ${count(more)} more periods held`
    : `quads · ${count(more)} retracted`;
  at('atoms').textContent = count(status.atoms);
  at('storage').textContent = size(status.bytes);
  at('log').textContent = size(status.log.bytes);
  at('logline').textContent =
    `log · transaction ${count(status.log.transaction)}, checkpoint ${count(status.log.checkpoint)}`;
  at('server').textContent = `${server} on ${status.runtime}`;
  at('server').title = commit ? `commit ${commit}` : '';
  at('change').hidden = !status.updates;

  at('graphcount').textContent = count(status.graphCount);
  at('graphs').replaceChildren(...status.graphs.map(graph => {
    const choose = element('button', graph);
    choose.type = 'button';
    choose.addEventListener('click', () => {
      at('query').value = `SELECT * WHERE { GRAPH <${graph}> { ?s ?p ?o } } LIMIT 100`;
      run(false);
    });
    const item = element('li');
    item.append(choose);
    return item;
  }));
  if (status.graphs.length < status.graphCount)
    at('graphs').append(element('li', `and ${count(status.graphCount - status.graphs.length)} more`));
}

function cell(term) {
  if (!term) return element('td');
  if (term.type === 'uri') return element('td', term.value, 'iri');
  if (term.type === 'bnode') return element('td', `_:${term.value}`);
  const made = element('td', term.value);
  const kind = term['xml:lang'] ? `@${term['xml:lang']}`
    : term.datatype && !term.datatype.endsWith('#string') ? term.datatype.replace(/^.*[#/]/, '') : '';
  if (kind) made.append(' ', element('small', kind));
  return made;
}

const most = 1000;

function showRows(result) {
  const table = element('table');
  const head = element('tr');
  for (const name of result.head.vars) head.append(element('th', name));
  table.append(head);
  for (const row of result.results.bindings.slice(0, most)) {
    const line = element('tr');
    for (const name of result.head.vars) line.append(cell(row[name]));
    table.append(line);
  }
  at('answer').replaceChildren(table);
  const rows = result.results.bindings.length;
  return rows > most ? `${count(rows)} rows, the first ${count(most)} shown` : `${count(rows)} ${rows === 1 ? 'row' : 'rows'}`;
}

function say(text, bad) {
  at('note').textContent = text;
  at('note').className = bad ? 'bad' : '';
}

async function run(update) {
  const text = at('query').value.trim();
  if (!text) return;
  at('run').disabled = at('change').disabled = true;
  at('answer').replaceChildren();
  say('Running…');
  const began = performance.now();
  try {
    const response = await fetch(update ? 'sparql/update' : 'sparql', {
      method: 'POST',
      headers: {
        'Content-Type': `application/sparql-${update ? 'update' : 'query'}; charset=utf-8`,
        'Accept': 'application/sparql-results+json, text/turtle;q=0.9'
      },
      body: text
    });
    const took = `${Math.round(performance.now() - began)} ms`;
    const kind = response.headers.get('Content-Type') || '';
    if (!response.ok) {
      const body = await response.text();
      let message = body;
      try { message = JSON.parse(body).message; } catch { /* not JSON: the body as it is */ }
      say(message || `${response.status} ${response.statusText}`, true);
    } else if (update) {
      const done = await response.json();
      say(`${count(done.affected)} changed · ${took}`);
      showStatus();
    } else if (kind.includes('sparql-results+json')) {
      const result = await response.json();
      if ('boolean' in result) {
        at('answer').replaceChildren(element('p', result.boolean ? 'Yes' : 'No', 'truth'));
        say(took);
      } else {
        say(`${showRows(result)} · ${took}`);
      }
    } else {
      at('answer').replaceChildren(element('pre', await response.text()));
      say(took);
    }
  } catch (failure) {
    say(`The store does not answer: ${failure.message}`, true);
  } finally {
    at('run').disabled = at('change').disabled = false;
  }
}

at('run').addEventListener('click', () => run(false));
at('change').addEventListener('click', () => run(true));
at('query').addEventListener('keydown', pressed => {
  if (pressed.key === 'Enter' && (pressed.ctrlKey || pressed.metaKey)) run(false);
});

showStatus();
setInterval(showStatus, 10000);
