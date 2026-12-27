// Package main generates the gob test fixtures in testdata/.
// Run it from GobDotNet.Tests, where its go.mod is: go run generate_testdata.go
//
// The output is deterministic: running it again rewrites every fixture with the
// same bytes. A map with more than one entry is the exception gob makes, since it
// writes entries in Go's randomized iteration order, so such fixtures go through
// genOrdered, which encodes until the entries come out in a fixed order.
package main

import (
	"bytes"
	"encoding/gob"
	"encoding/json"
	"fmt"
	"log"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"time"

	"github.com/codepuke/gobdotnet/tests/samename/a"
	"github.com/codepuke/gobdotnet/tests/samename/b"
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

// Event holds one value of each marshaler kind gob still sends: time.Time is a
// GobEncoder and uuid.UUID a BinaryMarshaler.
type Event struct {
	Name string
	At   time.Time
	ID   uuid.UUID
}

// Timeline holds Events, so a stream of several re-encodes as one struct.
type Timeline struct {
	Events []Event
}

// Stamps holds time.Time and uuid.UUID values in the places Go sends a marshaler
// type without its name: a pointer, a map key or value, an array element. Once
// the stream has sent the type unnamed, the plain field At is unnamed too.
type Stamps struct {
	Ptr    *time.Time
	ByName map[string]time.Time
	ByTime map[time.Time]string
	Pair   [2]time.Time
	At     time.Time
	ID     *uuid.UUID
}

// Wide300 has 300 int fields, F0 to F299. A slice of zero Wide300 values
// costs one byte per element and spends 300 slots of a decoder's zero-value
// budget per element. The same type, in the same shape, makes the threshold
// streams of pygob and gobts.
type Wide300 struct {
	F0, F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12, F13, F14, F15, F16, F17, F18, F19                               int
	F20, F21, F22, F23, F24, F25, F26, F27, F28, F29, F30, F31, F32, F33, F34, F35, F36, F37, F38, F39                     int
	F40, F41, F42, F43, F44, F45, F46, F47, F48, F49, F50, F51, F52, F53, F54, F55, F56, F57, F58, F59                     int
	F60, F61, F62, F63, F64, F65, F66, F67, F68, F69, F70, F71, F72, F73, F74, F75, F76, F77, F78, F79                     int
	F80, F81, F82, F83, F84, F85, F86, F87, F88, F89, F90, F91, F92, F93, F94, F95, F96, F97, F98, F99                     int
	F100, F101, F102, F103, F104, F105, F106, F107, F108, F109, F110, F111, F112, F113, F114, F115, F116, F117, F118, F119 int
	F120, F121, F122, F123, F124, F125, F126, F127, F128, F129, F130, F131, F132, F133, F134, F135, F136, F137, F138, F139 int
	F140, F141, F142, F143, F144, F145, F146, F147, F148, F149, F150, F151, F152, F153, F154, F155, F156, F157, F158, F159 int
	F160, F161, F162, F163, F164, F165, F166, F167, F168, F169, F170, F171, F172, F173, F174, F175, F176, F177, F178, F179 int
	F180, F181, F182, F183, F184, F185, F186, F187, F188, F189, F190, F191, F192, F193, F194, F195, F196, F197, F198, F199 int
	F200, F201, F202, F203, F204, F205, F206, F207, F208, F209, F210, F211, F212, F213, F214, F215, F216, F217, F218, F219 int
	F220, F221, F222, F223, F224, F225, F226, F227, F228, F229, F230, F231, F232, F233, F234, F235, F236, F237, F238, F239 int
	F240, F241, F242, F243, F244, F245, F246, F247, F248, F249, F250, F251, F252, F253, F254, F255, F256, F257, F258, F259 int
	F260, F261, F262, F263, F264, F265, F266, F267, F268, F269, F270, F271, F272, F273, F274, F275, F276, F277, F278, F279 int
	F280, F281, F282, F283, F284, F285, F286, F287, F288, F289, F290, F291, F292, F293, F294, F295, F296, F297, F298, F299 int
}

// --- Types for the fixtures each written by a fresh process (see genFresh) ---

// A2 and B2 are two struct types Go first reaches as map values, so it sends
// both with an empty name.
type A2 struct{ K int }

// B2 is A2's unnamed sibling.
type B2 struct{ L string }

// TwoMaps holds two maps whose value types are unnamed structs on the wire.
type TwoMaps struct {
	MA map[string]A2
	MB map[string]B2
}

// PtrArray's array field is a pointer, which Go omits when nil: the only way
// an array field is absent from a stream Go writes.
type PtrArray struct {
	A *[3]int
	B int
}

// ValArray's array field Go always sends, all-zero included.
type ValArray struct {
	A [3]int
	B int
}

// SelfS, SelfM and SelfA are collection types that contain themselves, with no
// struct in the loop: Go's type S []S, type M map[string]M and type A [2][]A,
// registered for interfaces under those names (main.S, main.M, main.A). Here M
// names the sidecar map type, so the types are called SelfS and so on.
type SelfS []SelfS

// SelfM is a map type whose values are of its own type.
type SelfM map[string]SelfM

// SelfA is an array type whose elements are slices of its own type.
type SelfA [2][]SelfA

// SelfRef holds one of each, and a plain field after them.
type SelfRef struct {
	S SelfS
	M SelfM
	A SelfA
	N int
}

// SamePair, SameName and Twins hold struct types of packages a and b that share
// a bare name, which is all gob sends of it: a.Pair and b.Pair are both "Pair".
// Pair has the same fields in another order, Point other fields, and Twin the
// same fields, so a.Twin and b.Twin have one wire definition.
type SamePair struct {
	A a.Pair
	B b.Pair
}

// SameName holds a.Point and b.Point.
type SameName struct {
	A a.Point
	B b.Point
}

// Twins holds a.Twin and b.Twin, as fields and as a map's key and value.
type Twins struct {
	A a.Twin
	B b.Twin
	M map[a.Twin]b.Twin
}

// HasMap has two map fields: Go sends an empty map, which a receiver may write
// to, and omits a nil one.
type HasMap struct {
	M map[string]int
	N map[string]int
	X int
}

// TimeKeys has a map keyed by time.Time.
type TimeKeys struct {
	M map[time.Time]string
}

// HasBytes has a []byte field, which Go omits when empty.
type HasBytes struct {
	B []byte
	N int
}

// registerSameName registers the same-named types for interfaces under their
// package-qualified names.
func registerSameName() {
	gob.RegisterName("a.Point", a.Point{})
	gob.RegisterName("b.Point", b.Point{})
	gob.RegisterName("a.Twin", a.Twin{})
	gob.RegisterName("b.Twin", b.Twin{})
	gob.Register(Box{})
}

// Celsius is a named type that is not a struct: in an interface it travels as
// its underlying float64, under the name main.Celsius.
type Celsius float64

// wrappedTime is the time.Time in interface_wrapped.
var wrappedTime = time.Date(2024, time.January, 2, 3, 4, 5, 0, time.UTC)

// The values of S, M and A every self_ref fixture uses.
var (
	selfS = SelfS{SelfS{}, SelfS{SelfS{}}}
	selfM = SelfM{"a": SelfM{"b": nil}}
	selfA = SelfA{[]SelfA{{}}, nil}
)

// What tagged (go_verify) makes of selfS, selfM and selfA.
var (
	selfSJSON = []any{[]any{}, []any{[]any{}}}
	selfMJSON = M{"a": M{"b": M{}}}
	selfAJSON = []any{[]any{[]any{[]any{}, []any{}}}, []any{}}
)

// eventJSON is an Event's sidecar: the time as Go formats it, with its offset in
// seconds east of UTC, and the UUID as a string.
func eventJSON(e Event) M {
	_, offset := e.At.Zone()
	return M{"Name": e.Name, "At": e.At.Format(time.RFC3339Nano), "Offset": offset, "ID": e.ID.String()}
}

// M is a convenience alias for building JSON sidecar maps.
type M = map[string]interface{}

func main() {
	// gob allows one registered name per type in a process, and this one registers
	// Point{} below, so the fixture that needs gob.Register(&Point{}) is encoded by
	// a second run of this program (see interface_pointer_name).
	if len(os.Args) > 1 && os.Args[1] == "pointer-registered" {
		gob.Register(&Point{})
		must(gob.NewEncoder(os.Stdout).Encode([]any{&Point{X: 3, Y: 4}}))
		return
	}
	// "fresh name" writes the fixture name to stdout; see genFresh.
	if len(os.Args) == 3 && os.Args[1] == "fresh" {
		encodeFresh(os.Args[2], gob.NewEncoder(os.Stdout))
		return
	}
	// "wide300 n" writes make([]Wide300, n) to stdout; see genWide300.
	if len(os.Args) == 3 && os.Args[1] == "wide300" {
		n, err := strconv.Atoi(os.Args[2])
		if err != nil {
			log.Fatalf("wide300: %v", err)
		}
		must(gob.NewEncoder(os.Stdout).Encode(make([]Wide300, n)))
		return
	}

	// Register concrete types that may appear inside interface{} fields.
	gob.Register(Point{})

	dir := "testdata"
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

	// Both maps hold "one" and "two", in key order, so both are written with
	// "one" first.
	genOrdered(dir, "map_string_int", inOrder("one", "two"),
		func(e *gob.Encoder) { must(e.Encode(map[string]int{"one": 1, "two": 2})) },
		M{
			"type":      "map",
			"key_type":  "string",
			"elem_type": "int",
			"value":     map[string]int{"one": 1, "two": 2},
		})

	// map[int]string: JSON object keys are always strings, so the Python test
	// must convert them back to int. The "key_type" field signals this.
	genOrdered(dir, "map_int_string", inOrder("one", "two"),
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

	// --- Marshaler values ---
	// An Event with a non-UTC offset. Its nanoseconds are a multiple of 100, so a
	// DateTimeOffset holds the time exactly and re-encodes it unchanged.
	event := Event{
		Name: "launch",
		At:   time.Date(2009, time.November, 10, 23, 0, 0, 123456700, time.FixedZone("", 5*3600+30*60)),
		ID:   testUUID,
	}
	gen(dir, "struct_event",
		func(e *gob.Encoder) { must(e.Encode(event)) },
		M{"type": "struct", "gob_type": "Event", "value": eventJSON(event)})

	// Times Go encodes but a DateTimeOffset cannot hold: local mean time offsets,
	// which are not whole minutes (Go writes these as version 2, 16 bytes), years
	// outside 1 to 9999, and an offset beyond 14 hours.
	timeline := Timeline{Events: []Event{
		{Name: "amsterdam-lmt", At: time.Date(1900, 1, 1, 0, 0, 0, 0, time.FixedZone("LMT", 19*60+32)), ID: testUUID},
		{Name: "dublin-lmt", At: time.Date(1880, 1, 1, 0, 0, 0, 0, time.FixedZone("LMT", -(25*60+21))), ID: testUUID},
		{Name: "far-future", At: time.Date(20000, 1, 1, 0, 0, 0, 0, time.UTC), ID: testUUID},
		{Name: "before-year-1", At: time.Date(-1, 1, 1, 0, 0, 0, 0, time.UTC), ID: testUUID},
		{Name: "offset-15h", At: time.Date(2000, 1, 1, 0, 0, 0, 0, time.FixedZone("", 15*3600)), ID: testUUID},
	}}
	timelineJSON := make([]M, len(timeline.Events))
	for i, e := range timeline.Events {
		timelineJSON[i] = eventJSON(e)
	}
	gen(dir, "time_unrepresentable",
		func(e *gob.Encoder) { must(e.Encode(timeline)) },
		M{"type": "struct", "gob_type": "Timeline", "value": M{"Events": timelineJSON}})

	// --- Strings that are not valid UTF-8 ---
	// Go strings may hold any bytes. Replacing each invalid byte with U+FFFD
	// collapses these two keys into one. The sidecar gives each key's bytes in hex.
	genOrdered(dir, "map_invalid_utf8", inOrder("\x01\xfe\x04", "\x01\xff\x02"),
		func(e *gob.Encoder) { must(e.Encode(map[string]int{"\xff": 1, "\xfe": 2})) },
		M{
			"type":      "map",
			"key_type":  "string (hex)",
			"elem_type": "int",
			"value":     map[string]int{"ff": 1, "fe": 2},
		})

	// --- A nil interface map key ---
	// Written with the nil entry first: after the count (2), its key is a zero
	// name length, and its value 1 is the byte 2, just before the "a" entry's
	// concrete type name. (The count's own byte 2 after the singleton 0 must not
	// match too, or the other order passes.)
	genOrdered(dir, "map_nil_key", containing("\x02\x00\x02\x06string"),
		func(e *gob.Encoder) { must(e.Encode(map[any]int{nil: 1, "a": 2})) },
		M{
			"type":      "map",
			"key_type":  "interface",
			"elem_type": "int",
			"value":     []M{{"key": nil, "value": 1}, {"key": "a", "value": 2}},
		})

	// --- Marshaler values Go sends without a type name ---
	// The codecs are looked up by name, so these decode as GobEncoded with an
	// empty TypeName unless the destination type names the codec.
	stampTime := time.Date(2009, time.November, 10, 23, 0, 0, 0, time.UTC)
	gen(dir, "unnamed_marshalers",
		func(e *gob.Encoder) {
			later := stampTime.Add(time.Hour)
			must(e.Encode(Stamps{
				Ptr:    &stampTime,
				ByName: map[string]time.Time{"start": stampTime},
				ByTime: map[time.Time]string{stampTime: "start"},
				Pair:   [2]time.Time{stampTime, later},
				At:     later,
				ID:     &testUUID,
			}))
		},
		M{
			"type":     "struct",
			"gob_type": "Stamps",
			"value": M{
				"Ptr":    stampTime.Format(time.RFC3339Nano),
				"ByName": M{"start": stampTime.Format(time.RFC3339Nano)},
				"ByTime": M{stampTime.Format(time.RFC3339Nano): "start"},
				"Pair":   []string{stampTime.Format(time.RFC3339Nano), stampTime.Add(time.Hour).Format(time.RFC3339Nano)},
				"At":     stampTime.Add(time.Hour).Format(time.RFC3339Nano),
				"ID":     testUUID.String(),
			},
		})

	// A top-level pointer to a time.Time, as Go's Encode(&t) sends it.
	gen(dir, "time_pointer_toplevel",
		func(e *gob.Encoder) { must(e.Encode(&stampTime)) },
		M{"type": "gob_encoded", "gob_type": "", "time": stampTime.Format(time.RFC3339Nano)})

	// --- Interface names, kept verbatim ---
	// A struct decoded from an interface keeps the name Go registered it under,
	// so it re-encodes into an interface under the same name.
	gen(dir, "interface_point_slice",
		func(e *gob.Encoder) { must(e.Encode([]any{Point{X: 3, Y: 4}, Point{X: 5, Y: 6}})) },
		M{
			"type":      "slice",
			"elem_type": "interface",
			"go_names":  []string{"main.Point", "main.Point"},
			"value":     []M{{"gob_type": "Point", "X": 3, "Y": 4}, {"gob_type": "Point", "X": 5, "Y": 6}},
		})

	// gob.Register(&Point{}) registers the name "*main.Point", which Go sends for
	// a Point or a *Point in an interface.
	pointerRegistered, err := exec.Command(os.Args[0], "pointer-registered").Output()
	if err != nil {
		log.Fatalf("encode interface_pointer_name: %v", err)
	}
	writeFixture(dir, "interface_pointer_name", pointerRegistered,
		M{
			"type":      "slice",
			"elem_type": "interface",
			"go_names":  []string{"*main.Point"},
			"value":     []M{{"gob_type": "Point", "X": 3, "Y": 4}},
		})

	// --- The zero-value budget threshold, shared with pygob and gobts ---
	genWide300(dir, "zero_value_budget_fits", 5156)
	genWide300(dir, "zero_value_budget_exceeds", 5157)

	// --- Fixtures each written by a fresh process (see genFresh) ---

	// Array fields: absent (a nil *[3]int), a pointer to a zero array, an
	// all-zero array value, and an array value.
	genFresh(dir, "array_pointer_nil", nil, M{"type": "struct",
		"value": M{"gob_type": "PtrArray", "A": nil, "B": 7}})
	genFresh(dir, "array_pointer_zero", nil, M{"type": "struct",
		"value": M{"gob_type": "PtrArray", "A": []int{0, 0, 0}, "B": 7}})
	genFresh(dir, "array_value_zero", nil, M{"type": "struct",
		"value": M{"gob_type": "ValArray", "A": []int{0, 0, 0}, "B": 7}})
	genFresh(dir, "array_field", nil, M{"type": "struct",
		"value": M{"gob_type": "ValArray", "A": []int{1, 2, 3}, "B": 7}})

	// Collection types that contain themselves: in struct fields, at the top
	// level (three values), and in interfaces (registered as main.S and so on).
	genFresh(dir, "self_ref_fields", nil, M{"type": "struct",
		"value": M{"gob_type": "SelfRef", "S": selfSJSON, "M": selfMJSON, "A": selfAJSON, "N": 1}})
	genFresh(dir, "self_ref_toplevel", nil, M{"type": "multi",
		"value": []any{selfSJSON, selfMJSON, selfAJSON}})
	// Interface values of every kind, each in a Box (a stream of eight), with
	// the names Go sends them under; the Box in a Box nests two interfaces.
	genFresh(dir, "interface_wrapped", nil, M{"type": "multi",
		"go_names": []string{"int", "[]int", "map[string]int", "main.Celsius", "time.Time", "main.Point", "main.Box", ""},
		"value": []any{
			M{"type": "int", "value": 42},
			M{"type": "[]int", "value": []int{1, 2}},
			M{"type": "map[string]int", "value": M{"a": 1}},
			M{"type": "main.Celsius", "value": 21.5},
			M{"type": "time.Time", "value": wrappedTime.Format(time.RFC3339Nano)},
			M{"type": "main.Point", "value": M{"gob_type": "Point", "X": 3, "Y": 4}},
			M{"type": "main.Box", "value": M{"gob_type": "Box", "Value": "inner"}},
			M{"type": "<nil>", "value": nil},
		}})

	// A map whose interface keys are equal in .NET but distinct in Go, written
	// in the order of the literal.
	genFresh(dir, "interface_any_keys",
		inOrder("\x03int", "\x05int64", "\x04bool", "\x07float64", "\x06string"),
		M{"type": "map", "key_type": "interface", "elem_type": "int",
			"value": M{"int(1)": 1, "int64(1)": 2, "bool(true)": 3, "float64(1)": 4, "string(a)": 5}})

	// A top-level interface value holding a struct: Encode(&v) with v any.
	genFresh(dir, "interface_toplevel_point", nil, M{"type": "interface",
		"go_names": []string{"main.Point"},
		"value":    M{"type": "main.Point", "value": M{"gob_type": "Point", "X": 3, "Y": 4}}})

	genFresh(dir, "self_ref_interfaces", nil, M{"type": "slice", "elem_type": "interface",
		"go_names": []string{"main.S", "main.M", "main.A"},
		"value":    []any{selfSJSON, selfMJSON, selfAJSON}})

	// Two struct types sent with an empty name, which an encoder must still
	// tell apart.
	genFresh(dir, "unnamed_struct_types", nil, M{
		"type": "struct",
		"value": M{
			"gob_type": "TwoMaps",
			"MA":       M{"x": M{"gob_type": "A2", "K": 1}},
			"MB":       M{"y": M{"gob_type": "B2", "L": "z"}},
		},
	})

	// Two time.Time keys at one instant in two zones: distinct in Go, one
	// DateTimeOffset in .NET.
	genFresh(dir, "time_keys", inOrder("\x03utc", "\x05zoned"), M{"type": "struct",
		"value": M{"gob_type": "TimeKeys", "M": M{"2024-03-01T12:00:00Z": "utc", "2024-03-01T13:00:00+01:00": "zoned"}}})

	// Nil interfaces: first in a []any, as a map value and as a map key, and a
	// top-level nil interface (Encode(&x) with x a nil any).
	genFresh(dir, "interface_nils", nil, M{"type": "multi",
		"value": []any{[]any{nil, 1}, M{"a": nil}, M{"<nil>": 1}, nil}})

	// A []byte field, then the same type with it empty, which Go omits.
	genFresh(dir, "bytes_field", nil, M{"type": "multi",
		"value": []any{M{"gob_type": "HasBytes", "B": []int{1, 2, 3}, "N": 1}, M{"gob_type": "HasBytes", "B": []int{}, "N": 2}}})

	// An empty map field, which Go sends (count 0), beside a nil one, which it
	// omits.
	genFresh(dir, "map_empty_field", nil, M{"type": "struct",
		"value": M{"gob_type": "HasMap", "M": M{}, "N": nil, "X": 1}})

	// Struct types of two packages with one bare name (a.Pair and b.Pair are
	// both "Pair" on the wire): fields in another order, other fields, a
	// stream of one then the other, the two in interfaces, and two types with
	// one definition (a.Twin, b.Twin), which Go sends under two type IDs.
	genFresh(dir, "samename_pair", nil, M{"type": "struct",
		"value": M{"gob_type": "SamePair", "A": M{"gob_type": "Pair", "X": 1, "Y": 2},
			"B": M{"gob_type": "Pair", "Y": 3, "X": 4}}})
	genFresh(dir, "samename_point", nil, M{"type": "struct",
		"value": M{"gob_type": "SameName", "A": M{"gob_type": "Point", "X": 7},
			"B": M{"gob_type": "Point", "Name": "seven"}}})
	genFresh(dir, "samename_stream", nil, M{"type": "multi",
		"value": []any{M{"gob_type": "Point", "X": 7}, M{"gob_type": "Point", "Name": "seven"}}})
	genFresh(dir, "samename_iface", nil, M{"type": "multi",
		"go_names": []string{"a.Point", "b.Point"},
		"value": []any{
			M{"type": "a.Point", "value": M{"gob_type": "Point", "X": 7}},
			M{"type": "b.Point", "value": M{"gob_type": "Point", "Name": "seven"}},
		}})
	genFresh(dir, "samename_twins", nil, M{"type": "struct",
		"value": M{"gob_type": "Twins", "A": M{"gob_type": "Twin", "X": 1},
			"B": M{"gob_type": "Twin", "X": 2}, "M": M{"{3}": M{"gob_type": "Twin", "X": 4}}}})
	genFresh(dir, "samename_twins_iface", nil, M{"type": "multi",
		"go_names": []string{"a.Twin", "b.Twin"},
		"value": []any{
			M{"type": "a.Twin", "value": M{"gob_type": "Twin", "X": 5}},
			M{"type": "b.Twin", "value": M{"gob_type": "Twin", "X": 6}},
		}})

	fmt.Println("Done generating test data.")
}

// genWide300 writes make([]Wide300, n), all zero, as a fresh process encodes
// it: this program runs itself to do it, because type IDs are process-wide and
// this one has used many by now. The bytes are the same as pygob's and gobts's
// fixtures of the same name. In a fresh process Wide300 is type 64 and
// []Wide300 type 65, and the stream is three messages:
//
//	the []Wide300 definition, a 13-byte body;
//	the Wide300 definition, a 2,612-byte body;
//	the value: type ID (2 bytes), singleton marker (1), count (3), then one
//	0 byte per element: n + 6 bytes.
//
// The zero-value budget starts at 1,048,576 slots and earns 64 per byte of
// message body (length prefixes not counted), and each Wide300 spends 300.
// So n decodes when 300n <= 1,048,576 + 64(13 + 2,612 + n + 6), that is
// 236n <= 1,048,576 + 64 * 2,631 = 1,216,960, or n <= 5,156.6:
//
//	n = 5,156 decodes:  300 * 5,156 = 1,546,800 <= 1,546,944 earned;
//	n = 5,157 does not: 300 * 5,157 = 1,547,100 >  1,547,008 earned.
func genWide300(dir, name string, n int) {
	data, err := exec.Command(os.Args[0], "wide300", strconv.Itoa(n)).Output()
	if err != nil {
		log.Fatalf("encode %s: %v", name, err)
	}
	writeFixture(dir, name, data, M{"type": "slice", "elem_gob_type": "Wide300", "count": n})
}

// genFresh writes a fixture that a fresh run of this program encodes (the
// "fresh" subcommand, encodeFresh), so its type IDs start at 64 and its wire
// names and registrations do not depend on any fixture before it. When ordered
// is not nil, the encoding is repeated until ordered accepts it, as genOrdered
// does for a map with several entries.
func genFresh(dir, name string, ordered func([]byte) bool, sidecar interface{}) {
	for attempt := 0; attempt < 1000; attempt++ {
		data, err := exec.Command(os.Args[0], "fresh", name).Output()
		if err != nil {
			log.Fatalf("encode %s: %v", name, err)
		}
		if ordered == nil || ordered(data) {
			writeFixture(dir, name, data, sidecar)
			return
		}
	}
	log.Fatalf("%s: no encoding in the wanted entry order in 1000 attempts", name)
}

// registerSelfRef registers SelfS, SelfM and SelfA as main.S, main.M and
// main.A, the names Go gives type S, type M and type A in package main.
func registerSelfRef() {
	gob.RegisterName("main.S", SelfS{})
	gob.RegisterName("main.M", SelfM{})
	gob.RegisterName("main.A", SelfA{})
}

// encodeFresh encodes the genFresh fixture name with e.
func encodeFresh(name string, e *gob.Encoder) {
	switch name {
	case "unnamed_struct_types":
		must(e.Encode(TwoMaps{MA: map[string]A2{"x": {K: 1}}, MB: map[string]B2{"y": {L: "z"}}}))
	case "interface_wrapped":
		gob.Register(Celsius(0))
		gob.Register(time.Time{})
		gob.Register(map[string]int{})
		gob.Register(Point{})
		gob.Register(Box{})
		for _, v := range []any{42, []int{1, 2}, map[string]int{"a": 1}, Celsius(21.5), wrappedTime,
			Point{X: 3, Y: 4}, Box{Value: "inner"}, nil} {
			must(e.Encode(Box{Value: v}))
		}
	case "interface_any_keys":
		must(e.Encode(map[any]int{int(1): 1, int64(1): 2, true: 3, float64(1): 4, "a": 5}))
	case "interface_toplevel_point":
		gob.Register(Point{})
		var v any = Point{X: 3, Y: 4}
		must(e.Encode(&v))
	case "self_ref_fields":
		must(e.Encode(SelfRef{S: selfS, M: selfM, A: selfA, N: 1}))
	case "self_ref_toplevel":
		must(e.Encode(selfS))
		must(e.Encode(selfM))
		must(e.Encode(selfA))
	case "self_ref_interfaces":
		registerSelfRef()
		must(e.Encode([]any{selfS, selfM, selfA}))
	case "array_pointer_nil":
		must(e.Encode(PtrArray{B: 7}))
	case "array_pointer_zero":
		must(e.Encode(PtrArray{A: &[3]int{}, B: 7}))
	case "array_value_zero":
		must(e.Encode(ValArray{B: 7}))
	case "array_field":
		must(e.Encode(ValArray{A: [3]int{1, 2, 3}, B: 7}))
	case "time_keys":
		at := time.Date(2024, time.March, 1, 12, 0, 0, 0, time.UTC)
		must(e.Encode(TimeKeys{M: map[time.Time]string{at: "utc", at.In(time.FixedZone("", 3600)): "zoned"}}))
	case "interface_nils":
		must(e.Encode([]any{nil, 1}))
		must(e.Encode(map[string]any{"a": nil}))
		must(e.Encode(map[any]int{nil: 1}))
		var x any
		must(e.Encode(&x))
	case "bytes_field":
		must(e.Encode(HasBytes{B: []byte{1, 2, 3}, N: 1}))
		must(e.Encode(HasBytes{N: 2}))
	case "map_empty_field":
		must(e.Encode(HasMap{M: map[string]int{}, X: 1}))
	case "samename_pair":
		must(e.Encode(SamePair{A: a.Pair{X: 1, Y: 2}, B: b.Pair{Y: 3, X: 4}}))
	case "samename_point":
		must(e.Encode(SameName{A: a.Point{X: 7}, B: b.Point{Name: "seven"}}))
	case "samename_stream":
		must(e.Encode(a.Point{X: 7}))
		must(e.Encode(b.Point{Name: "seven"}))
	case "samename_iface":
		registerSameName()
		must(e.Encode(Box{Value: a.Point{X: 7}}))
		must(e.Encode(Box{Value: b.Point{Name: "seven"}}))
	case "samename_twins":
		must(e.Encode(Twins{A: a.Twin{X: 1}, B: b.Twin{X: 2}, M: map[a.Twin]b.Twin{{X: 3}: {X: 4}}}))
	case "samename_twins_iface":
		registerSameName()
		must(e.Encode(Box{Value: a.Twin{X: 5}}))
		must(e.Encode(Box{Value: b.Twin{X: 6}}))
	default:
		log.Fatalf("fresh: unknown fixture %q", name)
	}
}

// gen encodes a single gob value and writes both the .gob and .json sidecar.
func gen(dir, name string, encode func(*gob.Encoder), sidecar interface{}) {
	var buf bytes.Buffer
	encode(gob.NewEncoder(&buf))
	writeFixture(dir, name, buf.Bytes(), sidecar)
}

// writeFixture writes a fixture's gob bytes and its .json sidecar.
func writeFixture(dir, name string, data []byte, sidecar interface{}) {
	gobPath := filepath.Join(dir, name+".gob")
	if err := os.WriteFile(gobPath, data, 0644); err != nil {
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

// genOrdered is like gen for a stream holding a map with several entries. gob
// writes map entries in Go's randomized iteration order and offers no way to
// sort them, so encode until ordered accepts the bytes: the fixture then has
// the same entry order, and the same bytes, every time it is generated.
func genOrdered(dir, name string, ordered func([]byte) bool, encode func(*gob.Encoder), sidecar interface{}) {
	for attempt := 0; attempt < 1000; attempt++ {
		var buf bytes.Buffer
		encode(gob.NewEncoder(&buf))
		if ordered(buf.Bytes()) {
			writeFixture(dir, name, buf.Bytes(), sidecar)
			return
		}
	}
	log.Fatalf("%s: no encoding in the wanted entry order in 1000 attempts", name)
}

// inOrder reports whether the markers occur in the encoding in the order given,
// each one once.
func inOrder(markers ...string) func([]byte) bool {
	return func(data []byte) bool {
		last := -1
		for _, m := range markers {
			i := bytes.Index(data, []byte(m))
			if i <= last || bytes.LastIndex(data, []byte(m)) != i {
				return false
			}
			last = i
		}
		return true
	}
}

// containing reports whether the encoding contains marker.
func containing(marker string) func([]byte) bool {
	return func(data []byte) bool { return bytes.Contains(data, []byte(marker)) }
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
