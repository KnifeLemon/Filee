import { test } from 'node:test';
import assert from 'node:assert/strict';
import { outputName, validate, MAX_BYTES } from './convert.mjs';
test('output extensions and names', () => {
  assert.equal(outputName('photo.final.png','image/jpeg'),'photo.final.jpg');
  assert.equal(outputName('photo.jpg','image/webp'),'photo.webp');
  assert.throws(() => outputName('x','application/pdf'));
});
test('reject invalid inputs and size', () => {
  assert.doesNotThrow(() => validate({name:'a.PNG',type:'image/png',size:8}));
  for (const f of [{name:'a.svg',type:'image/svg+xml',size:8},{name:'a.png',type:'text/html',size:8},{name:'a.png',type:'image/png',size:0},{name:'a.png',type:'image/png',size:MAX_BYTES+1}]) assert.throws(() => validate(f));
});
