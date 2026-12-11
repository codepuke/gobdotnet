// Package main generates gob test fixtures for the pygob test suite.
// Run from the project root with: go run tests/generate_testdata.go
package main

import (
	"bytes"
	"encoding/gob"
	"encoding/json"
	"fmt"
	"log"
	"os"
	"path/filepath"
	"time"

	"github.com/google/uuid"
)

// --- Struct types used as test data ---

// Point is a simple two-field struct used in many tests.
type Point struct {
	X int
	Y int
}

// MixedStruct has fields of several different types.
type MixedStruct struct {
	Name   string
	Age    int
	Score  float64
	Active bool
}

// NestedStruct contains another struct as a field.
type NestedStruct struct {
	Label  string
	Origin Point
}

// PartialStruct is encoded with some fields left at their zero value.
type PartialStruct struct {
	Name  string
	Value int
	Extra float64
}

// Box holds an interface field so we can test interface encoding.
type Box struct {
	Value any
}

// HasUUID wraps a uuid.UUID field to test BinaryMarshaler encoding.
type HasUUID struct {
	ID uuid.UUID
}

// --- Types for the nested-interface fixtures ---
//
// When an interface value's concrete type is new to the stream, gob sends the
// type definition mid-value. At the top level the definition ends the current
// message and the value continues in a later one; inside another interface's
// value the definition goes inline, followed by the length of the next chunk.

// Leaf is the innermost concrete type of the nested-interface fixtures.
type Leaf struct{ X int }

// Inner holds an interface, so an Inner inside an interface nests two levels.
type Inner struct{ J any }

// Mid adds a third level of interface nesting.
type Mid struct{ K any }

// Outer has an interface field followed by a plain field, which must survive
// the message split the interface causes.
type Outer struct {
	I    any
	Tail string
}

// Bag holds a slice and a map of interfaces; it travels inside an interface.
type Bag struct {
	Items []any
	Index map[string]any
}

// Vec and Path need several new definitions when first sent in an interface:
// Path itself, []Vec and Vec.
type Vec struct{ X, Y int }

// Path is a concrete type with a slice-of-struct field.
type Path struct {
	Name string
	Pts  []Vec
}

// Node is self-referential: its wire definition names its own type ID.
type Node struct {
	Val  int
	Next *Node
}

// M is a convenience alias for building JSON sidecar maps.
type M = map[string]interface{}

func main() {
	// Register concrete types that may appear inside interface{} fields.
	gob.Register(Point{})

	dir := filepath.Join("tests", "testdata")
	if err := os.MkdirAll(dir, 0755); err != nil {
		log.Fatalf("mkdir %s: %v", dir, err)
	}

	// --- Scalar booleans ---

	gen(dir, "scalar_bool_true",
		func(e *gob.Encoder) { must(e.Encode(true)) },
		M{"type": "bool", "value": true})

	gen(dir, "scalar_bool_false",
		func(e *gob.Encoder) { must(e.Encode(false)) },
		M{"type": "bool", "value": false})

	// --- Scalar signed integers ---

	gen(dir, "scalar_int_zero",
		func(e *gob.Encoder) { must(e.Encode(int(0))) },
		M{"type": "int", "value": 0})

	gen(dir, "scalar_int_positive",
		func(e *gob.Encoder) { must(e.Encode(int(42))) },
		M{"type": "int", "value": 42})

	gen(dir, "scalar_int_negative",
		func(e *gob.Encoder) { must(e.Encode(int(-42))) },
		M{"type": "int", "value": -42})

	gen(dir, "scalar_int_large",
		func(e *gob.Encoder) { must(e.Encode(int(1 << 60))) },
		M{"type": "int", "value": int64(1 << 60)})

	// --- Scalar unsigned integers ---

	gen(dir, "scalar_uint",
		func(e *gob.Encoder) { must(e.Encode(uint(42))) },
		M{"type": "uint", "value": uint64(42)})

	gen(dir, "scalar_uint_large",
		func(e *gob.Encoder) { must(e.Encode(uint(1 << 63))) },
		M{"type": "uint", "value": uint64(1 << 63)})

	// --- Scalar floats ---

	gen(dir, "scalar_float",
		func(e *gob.Encoder) { must(e.Encode(float64(3.14159))) },
		M{"type": "float", "value": 3.14159})

	gen(dir, "scalar_float_zero",
		func(e *gob.Encoder) { must(e.Encode(float64(0.0))) },
		M{"type": "float", "value": 0.0})

	gen(dir, "scalar_float_negative",
		func(e *gob.Encoder) { must(e.Encode(float64(-273.15))) },
		M{"type": "float", "value": -273.15})

	// --- Scalar complex ---

	gen(dir, "scalar_complex",
		func(e *gob.Encoder) { must(e.Encode(complex128(1 + 2i))) },
		M{"type": "complex", "value": M{"real": 1.0, "imag": 2.0}})

	// --- Scalar strings ---

	gen(dir, "scalar_string",
		func(e *gob.Encoder) { must(e.Encode("hello, 世界")) },
		M{"type": "string", "value": "hello, 世界"})

	gen(dir, "scalar_string_empty",
		func(e *gob.Encoder) { must(e.Encode("")) },
		M{"type": "string", "value": ""})

	// --- Scalar bytes ---
	// json.Marshal encodes []byte as base64; Python tests must base64-decode.

	gen(dir, "scalar_bytes",
		func(e *gob.Encoder) { must(e.Encode([]byte("hello"))) },
		M{"type": "bytes", "value": []byte("hello")})

	// --- Structs ---

	gen(dir, "struct_simple",
		func(e *gob.Encoder) { must(e.Encode(Point{X: 22, Y: 33})) },
		M{
			"type":     "struct",
			"gob_type": "Point",
			"value":    M{"X": 22, "Y": 33},
			"fields":   M{"X": "int", "Y": "int"},
		})

	gen(dir, "struct_mixed",
		func(e *gob.Encoder) {
			must(e.Encode(MixedStruct{Name: "Alice", Age: 30, Score: 9.5, Active: true}))
		},
		M{
			"type":     "struct",
			"gob_type": "MixedStruct",
			"value":    M{"Name": "Alice", "Age": 30, "Score": 9.5, "Active": true},
			"fields":   M{"Name": "string", "Age": "int", "Score": "float", "Active": "bool"},
		})

	gen(dir, "struct_nested",
		func(e *gob.Encoder) {
			must(e.Encode(NestedStruct{Label: "test", Origin: Point{X: 1, Y: 2}}))
		},
		M{
			"type":     "struct",
			"gob_type": "NestedStruct",
			"value":    M{"Label": "test", "Origin": M{"X": 1, "Y": 2}},
			"fields":   M{"Label": "string", "Origin": "Point"},
		})

	// PartialStruct encoded with Value=0 and Extra=0.0; gob omits zero fields on
	// the wire, so the decoder must supply Python zero values for missing fields.
	gen(dir, "struct_zero_fields",
		func(e *gob.Encoder) {
			must(e.Encode(PartialStruct{Name: "Bob"}))
		},
		M{
			"type":     "struct",
			"gob_type": "PartialStruct",
			"value":    M{"Name": "Bob", "Value": 0, "Extra": 0.0},
			"fields":   M{"Name": "string", "Value": "int", "Extra": "float"},
		})

	// --- Slices ---

	gen(dir, "slice_int",
		func(e *gob.Encoder) { must(e.Encode([]int{1, 2, 3})) },
		M{"type": "slice", "elem_type": "int", "value": []int{1, 2, 3}})

	gen(dir, "slice_string",
		func(e *gob.Encoder) { must(e.Encode([]string{"a", "b", "c"})) },
		M{"type": "slice", "elem_type": "string", "value": []string{"a", "b", "c"}})

	gen(dir, "slice_empty",
		func(e *gob.Encoder) { must(e.Encode([]int{})) },
		M{"type": "slice", "elem_type": "int", "value": []int{}})

	// --- Array ---

	gen(dir, "array_int",
		func(e *gob.Encoder) { must(e.Encode([3]int{10, 20, 30})) },
		M{"type": "array", "elem_type": "int", "value": []int{10, 20, 30}})

	// --- Maps ---

	gen(dir, "map_string_int",
		func(e *gob.Encoder) { must(e.Encode(map[string]int{"one": 1, "two": 2})) },
		M{
			"type":      "map",
			"key_type":  "string",
			"elem_type": "int",
			"value":     map[string]int{"one": 1, "two": 2},
		})

	// map[int]string: JSON object keys are always strings, so the Python test
	// must convert them back to int. The "key_type" field signals this.
	gen(dir, "map_int_string",
		func(e *gob.Encoder) { must(e.Encode(map[int]string{1: "one", 2: "two"})) },
		M{
			"type":      "map",
			"key_type":  "int",
			"elem_type": "string",
			"value":     map[string]string{"1": "one", "2": "two"},
		})

	gen(dir, "map_empty",
		func(e *gob.Encoder) { must(e.Encode(map[string]int{})) },
		M{
			"type":      "map",
			"key_type":  "string",
			"elem_type": "int",
			"value":     map[string]int{},
		})

	// --- Nested composites ---

	gen(dir, "nested_slice_of_structs",
		func(e *gob.Encoder) {
			must(e.Encode([]Point{{X: 1, Y: 2}, {X: 3, Y: 4}}))
		},
		M{
			"type":          "slice",
			"elem_type":     "struct",
			"elem_gob_type": "Point",
			"value":         []M{{"X": 1, "Y": 2}, {"X": 3, "Y": 4}},
		})

	gen(dir, "nested_map_of_structs",
		func(e *gob.Encoder) {
			must(e.Encode(map[string]Point{"a": {X: 1, Y: 2}}))
		},
		M{
			"type":          "map",
			"key_type":      "string",
			"elem_type":     "struct",
			"elem_gob_type": "Point",
			"value":         map[string]M{"a": {"X": 1, "Y": 2}},
		})

	// --- Interface value ---
	// Box.Value is an interface; the concrete value Point must be registered
	// (gob.Register(Point{}) above registers it as "main.Point").

	gen(dir, "interface_value",
		func(e *gob.Encoder) {
			must(e.Encode(Box{Value: Point{X: 3, Y: 4}}))
		},
		M{
			"type":     "struct",
			"gob_type": "Box",
			"value": M{
				"Value": M{"gob_type": "Point", "X": 3, "Y": 4},
			},
			"fields": M{"Value": "interface"},
		})

	// --- BinaryMarshaler: time.Time ---
	// time.Time implements encoding.BinaryMarshaler; gob encodes it as opaque bytes.

	goTime := time.Date(2009, time.November, 10, 23, 0, 0, 0, time.UTC)
	gen(dir, "scalar_time",
		func(e *gob.Encoder) { must(e.Encode(goTime)) },
		// Gob uses the unqualified type name; "Time" not "time.Time".
		M{"type": "gob_encoded", "gob_type": "Time", "time_unix": goTime.Unix()})

	// --- BinaryMarshaler: uuid.UUID (github.com/google/uuid) ---
	// uuid.UUID implements encoding.BinaryMarshaler (16 raw bytes).
	// The gob type name is the unqualified Go type name: "UUID".

	testUUID := uuid.MustParse("6ba7b810-9dad-11d1-80b4-00c04fd430c8")
	gen(dir, "scalar_uuid",
		func(e *gob.Encoder) { must(e.Encode(testUUID)) },
		M{"type": "gob_encoded", "gob_type": "UUID", "uuid_str": testUUID.String()})

	gen(dir, "struct_with_uuid",
		func(e *gob.Encoder) { must(e.Encode(HasUUID{ID: testUUID})) },
		M{
			"type":     "struct",
			"gob_type": "HasUUID",
			"value":    M{"ID": M{"type": "gob_encoded", "gob_type": "UUID", "uuid_str": testUUID.String()}},
			"fields":   M{"ID": "UUID"},
		})

	// --- Multi-message stream ---
	// Two values encoded with the same Encoder so the type definition is sent
	// only once and reused on the second value.

	genMulti(dir, "multi_message",
		func(e *gob.Encoder) {
			must(e.Encode(Point{X: 1, Y: 2}))
			must(e.Encode(Point{X: 3, Y: 4}))
		},
		[]interface{}{
			M{
				"type":     "struct",
				"gob_type": "Point",
				"value":    M{"X": 1, "Y": 2},
				"fields":   M{"X": "int", "Y": "int"},
			},
			M{
				"type":     "struct",
				"gob_type": "Point",
				"value":    M{"X": 3, "Y": 4},
				"fields":   M{"X": "int", "Y": "int"},
			},
		})

	// --- Nested interfaces ---
	// Registered here, after every earlier fixture, so their type IDs are
	// unchanged. Each stream repeats a shape so the second value exercises the
	// case where every type is already known and no definitions are inline.

	gob.Register(Leaf{})
	gob.Register(Inner{})
	gob.Register(Mid{})
	gob.Register(Bag{})
	gob.Register(Path{})

	leaf := func(x int) M { return M{"gob_type": "Leaf", "X": x} }
	inner := func(j interface{}) M { return M{"gob_type": "Inner", "J": j} }
	outer := func(i interface{}, tail string) M {
		return M{"type": "struct", "gob_type": "Outer", "value": M{"I": i, "Tail": tail}}
	}

	genMulti(dir, "interface_nested",
		func(e *gob.Encoder) {
			must(e.Encode(Outer{I: Inner{J: Leaf{X: 1}}, Tail: "a"}))
			must(e.Encode(Outer{I: Inner{J: Leaf{X: 2}}, Tail: "b"}))
			must(e.Encode(Outer{Tail: "c"}))
		},
		[]interface{}{
			outer(inner(leaf(1)), "a"),
			outer(inner(leaf(2)), "b"),
			outer(nil, "c"),
		})

	genMulti(dir, "interface_nested_3level",
		func(e *gob.Encoder) {
			must(e.Encode(Outer{I: Mid{K: Inner{J: Leaf{X: 5}}}, Tail: "x"}))
			must(e.Encode(Outer{I: Mid{K: Inner{J: Leaf{X: 6}}}, Tail: "y"}))
		},
		[]interface{}{
			outer(M{"gob_type": "Mid", "K": inner(leaf(5))}, "x"),
			outer(M{"gob_type": "Mid", "K": inner(leaf(6))}, "y"),
		})

	// A Bag inside an interface holds a slice and a map of interfaces, whose
	// elements define Leaf and Inner mid-slice, and include non-struct values
	// (string, int, []int) that travel with the singleton wrapper.
	bag := func(n int) Bag {
		return Bag{
			Items: []any{Leaf{X: n}, Inner{J: Leaf{X: n + 1}}, "s", n + 2, []int{n, n}},
			Index: map[string]any{"k": Leaf{X: n + 3}},
		}
	}
	bagJSON := func(n int) M {
		return M{
			"gob_type": "Bag",
			"Items":    []interface{}{leaf(n), inner(leaf(n + 1)), "s", n + 2, []int{n, n}},
			"Index":    M{"k": leaf(n + 3)},
		}
	}
	genMulti(dir, "interface_nested_collections",
		func(e *gob.Encoder) {
			must(e.Encode(Outer{I: bag(10), Tail: "first"}))
			must(e.Encode(Outer{I: bag(20), Tail: "second"}))
		},
		[]interface{}{
			outer(bagJSON(10), "first"),
			outer(bagJSON(20), "second"),
		})

	// Interface values whose concrete types are not structs.
	genMulti(dir, "interface_scalar",
		func(e *gob.Encoder) {
			must(e.Encode(Box{Value: 42}))
			must(e.Encode(Box{Value: "hi"}))
			must(e.Encode(Box{Value: []int{1, 2}}))
		},
		[]interface{}{
			M{"type": "struct", "gob_type": "Box", "value": M{"Value": 42}},
			M{"type": "struct", "gob_type": "Box", "value": M{"Value": "hi"}},
			M{"type": "struct", "gob_type": "Box", "value": M{"Value": []int{1, 2}}},
		})

	// A top-level slice of interfaces: the first element's definition splits
	// the message, so the slice's elements span two messages.
	gen(dir, "interface_slice",
		func(e *gob.Encoder) {
			must(e.Encode([]any{Leaf{X: 1}, Leaf{X: 2}, Inner{J: Leaf{X: 3}}}))
		},
		M{
			"type":      "slice",
			"elem_type": "interface",
			"value":     []interface{}{leaf(1), leaf(2), inner(leaf(3))},
		})

	// Path needs three new definitions (Path, []Vec, Vec): the first ends the
	// value's message and the other two follow as messages of their own.
	genMulti(dir, "interface_multi_defs",
		func(e *gob.Encoder) {
			must(e.Encode(Box{Value: Path{Name: "p", Pts: []Vec{{1, 2}, {3, 4}}}}))
			must(e.Encode(Box{Value: Path{Name: "q", Pts: []Vec{{5, 6}}}}))
		},
		[]interface{}{
			M{"type": "struct", "gob_type": "Box", "value": M{"Value": M{
				"gob_type": "Path", "Name": "p", "Pts": []M{{"X": 1, "Y": 2}, {"X": 3, "Y": 4}}}}},
			M{"type": "struct", "gob_type": "Box", "value": M{"Value": M{
				"gob_type": "Path", "Name": "q", "Pts": []M{{"X": 5, "Y": 6}}}}},
		})

	// A top-level interface value: encoding a pointer to an interface sends
	// the value with the bootstrap interface type ID 8, in the singleton
	// wrapper, and the concrete type's definition splits the message.
	gen(dir, "interface_toplevel",
		func(e *gob.Encoder) {
			var v any = Leaf{X: 9}
			must(e.Encode(&v))
		},
		M{"type": "interface", "value": leaf(9)})

	// --- Recursive type ---
	// Node's field Next has Node's own type ID on the wire.

	gen(dir, "recursive_type",
		func(e *gob.Encoder) {
			must(e.Encode(Node{Val: 1, Next: &Node{Val: 2, Next: &Node{Val: 3}}}))
		},
		M{
			"type":     "struct",
			"gob_type": "Node",
			"value":    M{"Val": 1, "Next": M{"Val": 2, "Next": M{"Val": 3, "Next": nil}}},
		})

	fmt.Println("Done generating test data.")
}

// gen encodes a single gob value and writes both the .gob and .json sidecar.
func gen(dir, name string, encode func(*gob.Encoder), sidecar interface{}) {
	var buf bytes.Buffer
	enc := gob.NewEncoder(&buf)
	encode(enc)

	gobPath := filepath.Join(dir, name+".gob")
	if err := os.WriteFile(gobPath, buf.Bytes(), 0644); err != nil {
		log.Fatalf("write %s: %v", gobPath, err)
	}

	jsonBytes, err := json.MarshalIndent(sidecar, "", "  ")
	if err != nil {
		log.Fatalf("marshal json for %s: %v", name, err)
	}
	jsonPath := filepath.Join(dir, name+".json")
	if err := os.WriteFile(jsonPath, jsonBytes, 0644); err != nil {
		log.Fatalf("write %s: %v", jsonPath, err)
	}

	fmt.Printf("  wrote %s (.gob + .json)\n", name)
}

// genMulti is like gen but writes multiple gob values with a shared encoder,
// and the JSON sidecar is an array of per-message expected values.
func genMulti(dir, name string, encode func(*gob.Encoder), sidecar interface{}) {
	gen(dir, name, encode, sidecar)
}

func must(err error) {
	if err != nil {
		log.Fatalf("gob encode: %v", err)
	}
}
