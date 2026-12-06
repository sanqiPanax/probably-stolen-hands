"""Tests for the Easy Save 3 reader.

All fixtures are synthetic strings — no personal save data is committed.
"""

import json

import pytest

from pshands import es3


def test_plain_json_passes_through():
    assert es3.loads('{"a": 1}') == {"a": 1}


def test_bare_int_keys_are_quoted():
    assert es3.loads('{"d":{8376:{"x":1}}}') == {"d": {"8376": {"x": 1}}}


def test_negative_int_keys_are_quoted():
    # The real save uses this for a coordinate dictionary.
    assert es3.loads('{"c":{"1":{"x":0},-103:{"x":7}}}') == {
        "c": {"1": {"x": 0}, "-103": {"x": 7}}
    }


def test_numeric_colon_inside_a_string_is_left_alone():
    assert es3.loads('{"s":"a,12:b"}') == {"s": "a,12:b"}


def test_stray_backslash_is_escaped():
    # ES3 emits invalid escapes such as a backslash before a CJK quote.
    assert es3.loads('{"s":"\\“x"}') == {"s": "\\“x"}


def test_valid_escapes_are_preserved():
    assert es3.loads('{"s":"a\\nb\\"c\\\\d"}') == {"s": 'a\nb"c\\d'}


def test_unicode_escape_is_preserved():
    assert es3.loads('{"s":"\\u4e2d"}') == {"s": "中"}


def test_truncated_unicode_escape_is_not_eaten():
    assert es3.loads('{"s":"\\u4e2"}')["s"] == "\\u4e2"


def test_unwrap_collapses_type_wrappers():
    raw = {"playerStore": {"__type": "PlayerStore,Assembly-CSharp", "value": {"cash": 5}}}
    assert es3.unwrap(raw) == {"playerStore": {"cash": 5}}


def test_unwrap_keeps_objects_that_only_look_wrapped():
    raw = {"a": {"__type": "X", "value": 1, "other": 2}}
    assert es3.unwrap(raw) == {"a": {"__type": "X", "value": 1, "other": 2}}


def test_quoting_survives_nested_and_strings():
    text = '{"a":{1:{"b":{2:[{"c":3}]}}},"s":"{9: not a key}"}'
    parsed = es3.loads(text)
    assert parsed["a"]["1"]["b"]["2"] == [{"c": 3}]
    assert parsed["s"] == "{9: not a key}"


@pytest.mark.parametrize("text", ['{"a":1}', "[]", "null"])
def test_accepts_non_object_roots(text):
    assert es3.loads(text) is not None or text == "null"


def test_round_trip_through_json_dump():
    text = '{"d":{1:{2:"x"}}}'
    assert json.loads(json.dumps(es3.loads(text))) == {"d": {"1": {"2": "x"}}}
