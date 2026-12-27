// Package main is a Go gob decoder used for Python→Go cross-validation tests.
// It reads gob bytes from stdin, decodes into the named test case's type, and
// writes a JSON result to stdout.
//
// Usage: go run ./tests/go_verify <test_name>
// Example: cat tests/testdata/struct_simple.gob | go run ./tests/go_verify struct_simple
package main

import (
	"bytes"
	"encoding/gob"
	"encoding/json"
	"fmt"
	"io"
	"os"
	"reflect"
	"time"

	"github.com/codepuke/gobdotnet/tests/samename/a"
	"github.com/codepuke/gobdotnet/tests/samename/b"
	"github.com/google/uuid"
)

// --- Struct types (must match generate_testdata.go exactly) ---

// Point is a simple two-field struct.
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

// Container holds an interface{} field.
type Container struct {
	Name  string
	Value interface{}
}

// HasUUID wraps a uuid.UUID field to test BinaryMarshaler encoding.
type HasUUID struct {
	ID uuid.UUID
}

// EventDuration has a time.Duration field to test GOB_DURATION encoding.
type EventDuration struct {
	Name    string
	Timeout time.Duration
}

// --- Nested-interface types (must match generate_testdata.go) ---

// Leaf is the innermost concrete type of the nested-interface cases.
type Leaf struct{ X int }

// Inner holds an interface, so an Inner inside an interface nests two levels.
type Inner struct{ J any }

// Mid adds a third level of interface nesting.
type Mid struct{ K any }

// Outer has an interface field followed by a plain field.
type Outer struct {
	I    any
	Tail string
}

// Bag holds a slice and a map of interfaces.
type Bag struct {
	Items []any
	Index map[string]any
}

// Wrapper holds an interface inside a plain struct field, with a field after.
type Wrapper struct {
	In    Outer
	After string
}

// Node is self-referential: its wire definition names its own type ID.
type Node struct {
	Val  int
	Next *Node
}

// Ping and Pong are mutually recursive, each through a pointer to the other.
type Ping struct {
	N    int
	Pong *Pong
}

// Pong is Ping's other half.
type Pong struct {
	M    int
	Ping *Ping
}

// Event holds one value of each marshaler kind gob still sends (must match
// generate_testdata.go).
type Event struct {
	Name string
	At   time.Time
	ID   uuid.UUID
}

// Timeline holds Events.
type Timeline struct {
	Events []Event
}

// Stamps holds marshaler values Go sends without a type name (must match
// generate_testdata.go).
type Stamps struct {
	Ptr    *time.Time
	ByName map[string]time.Time
	ByTime map[time.Time]string
	Pair   [2]time.Time
	At     time.Time
	ID     *uuid.UUID
}

// A2 and B2 are struct types Go sends unnamed (must match generate_testdata.go).
type A2 struct{ K int }

// B2 is A2's unnamed sibling.
type B2 struct{ L string }

// TwoMaps holds two maps whose value types are unnamed structs on the wire.
type TwoMaps struct {
	MA map[string]A2
	MB map[string]B2
}

// PtrArray's array field is absent when nil (must match generate_testdata.go).
type PtrArray struct {
	A *[3]int
	B int
}

// ValArray's array field is always sent.
type ValArray struct {
	A [3]int
	B int
}

// SelfS, SelfM and SelfA are collection types that contain themselves,
// registered as main.S, main.M and main.A (must match generate_testdata.go).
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

// Celsius is a named non-struct type, registered as main.Celsius (must match
// generate_testdata.go).
type Celsius float64

// Box holds one interface value (must match generate_testdata.go).
type Box struct {
	Value any
}

// SamePair, SameName and Twins hold same-named struct types of packages a and b
// (must match generate_testdata.go).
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

// HasMap has an empty map field and a nil one (must match generate_testdata.go).
type HasMap struct {
	M map[string]int
	N map[string]int
	X int
}

// HasBytes has a []byte field (must match generate_testdata.go).
type HasBytes struct {
	B []byte
	N int
}

// PointMap's key and value are one Go type, which must reach the field through
// one wire type ID: Go refuses a map whose key and value types are two IDs.
type PointMap struct {
	M map[Point]Point
}

// typedValue reports an interface value with its Go type, as %T prints it.
func typedValue(v any) map[string]any {
	if v == nil {
		return map[string]any{"type": "<nil>", "value": nil}
	}
	return map[string]any{"type": fmt.Sprintf("%T", v), "value": tagged(reflect.ValueOf(v))}
}

// eventJSON reports an Event as generate_testdata.go's sidecars do.
func eventJSON(e Event) map[string]any {
	_, offset := e.At.Zone()
	return map[string]any{"Name": e.Name, "At": e.At.Format(time.RFC3339Nano), "Offset": offset, "ID": e.ID.String()}
}

// --- Result type ---

type result struct {
	Ok    bool        `json:"ok"`
	Value interface{} `json:"value,omitempty"`
	Error string      `json:"error,omitempty"`
}

func writeOK(value interface{}) {
	enc := json.NewEncoder(os.Stdout)
	enc.SetEscapeHTML(false)
	_ = enc.Encode(result{Ok: true, Value: value})
}

func writeErr(msg string) {
	_ = json.NewEncoder(os.Stdout).Encode(result{Ok: false, Error: msg})
}

// decode is a generic helper that decodes gob bytes into a value of type T.
func decode[T any](data []byte) (T, error) {
	var v T
	return v, gob.NewDecoder(bytes.NewReader(data)).Decode(&v)
}

func run(testName string, data []byte) {
	switch testName {

	// --- Scalars: bool ---
	case "scalar_bool_true", "scalar_bool_false":
		v, err := decode[bool](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		writeOK(v)

	// --- Scalars: signed int ---
	case "scalar_int_zero", "scalar_int_positive", "scalar_int_negative", "scalar_int_large":
		v, err := decode[int](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		writeOK(v)

	// --- Scalars: unsigned int ---
	case "scalar_uint", "scalar_uint_large":
		v, err := decode[uint](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		// Emit as uint64 so json.Marshal doesn't truncate large values.
		writeOK(uint64(v))

	// --- Scalars: float ---
	case "scalar_float", "scalar_float_zero", "scalar_float_negative":
		v, err := decode[float64](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		writeOK(v)

	// --- Scalars: complex ---
	case "scalar_complex":
		v, err := decode[complex128](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		// encoding/json doesn't handle complex128; split into real/imag.
		writeOK(map[string]float64{"real": real(v), "imag": imag(v)})

	// --- Scalars: string ---
	case "scalar_string", "scalar_string_empty":
		v, err := decode[string](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		writeOK(v)

	// --- Scalars: bytes ---
	case "scalar_bytes":
		v, err := decode[[]byte](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		writeOK(v)

	// --- Structs ---
	case "struct_simple":
		v, err := decode[Point](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		writeOK(v)

	case "struct_mixed":
		v, err := decode[MixedStruct](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		writeOK(v)

	case "struct_nested":
		v, err := decode[NestedStruct](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		writeOK(v)

	case "struct_zero_fields":
		v, err := decode[PartialStruct](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		writeOK(v)

	// --- Slices ---
	case "slice_int", "slice_empty":
		v, err := decode[[]int](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		if v == nil {
			v = []int{}
		}
		writeOK(v)

	case "slice_string":
		v, err := decode[[]string](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		if v == nil {
			v = []string{}
		}
		writeOK(v)

	// --- Arrays ---
	case "array_int":
		v, err := decode[[3]int](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		writeOK(v)

	// --- Maps ---
	case "map_string_int", "map_empty":
		v, err := decode[map[string]int](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		if v == nil {
			v = map[string]int{}
		}
		writeOK(v)

	case "map_int_string":
		v, err := decode[map[int]string](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		// JSON object keys must be strings; convert int keys explicitly.
		out := make(map[string]string, len(v))
		for k, val := range v {
			out[fmt.Sprintf("%d", k)] = val
		}
		writeOK(out)

	// --- Nested composites ---
	case "nested_slice_of_structs":
		v, err := decode[[]Point](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		if v == nil {
			v = []Point{}
		}
		writeOK(v)

	case "nested_map_of_structs":
		v, err := decode[map[string]Point](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		if v == nil {
			v = map[string]Point{}
		}
		writeOK(v)

	// --- Interface value ---
	case "interface_value":
		v, err := decode[Container](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		writeOK(v)

	// --- Multi-message stream ---
	// Two Point values encoded with a shared Encoder (type def sent once).
	case "multi_message":
		dec := gob.NewDecoder(bytes.NewReader(data))
		var v1, v2 Point
		if err := dec.Decode(&v1); err != nil {
			writeErr(fmt.Sprintf("decode first message: %v", err))
			return
		}
		if err := dec.Decode(&v2); err != nil {
			writeErr(fmt.Sprintf("decode second message: %v", err))
			return
		}
		writeOK([]interface{}{v1, v2})

	// --- Nested interfaces: a stream of Outer values ---
	// Each value is reported with its dynamic types, so the C# side can check
	// that every interface decoded to the right concrete type.
	case "interface_nested":
		dec := gob.NewDecoder(bytes.NewReader(data))
		var out []any
		for {
			var v Outer
			err := dec.Decode(&v)
			if err == io.EOF {
				break
			}
			if err != nil {
				writeErr(fmt.Sprintf("decode value %d: %v", len(out), err))
				return
			}
			out = append(out, tagged(reflect.ValueOf(v)))
		}
		writeOK(out)

	case "recursive_type":
		v, err := decode[Node](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		writeOK(tagged(reflect.ValueOf(v)))

	case "mutual_recursion":
		v, err := decode[Ping](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		writeOK(tagged(reflect.ValueOf(v)))

	case "struct_event":
		v, err := decode[Event](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		writeOK(eventJSON(v))

	case "time_unrepresentable":
		v, err := decode[Timeline](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		events := make([]any, len(v.Events))
		for i, e := range v.Events {
			events[i] = eventJSON(e)
		}
		writeOK(map[string]any{"Events": events})

	// A map with interface keys, one of them nil. Keys are reported as Go
	// prints them: "<nil>" for the nil key.
	case "map_nil_key":
		v, err := decode[map[any]int](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		out := make(map[string]int, len(v))
		for k, n := range v {
			out[fmt.Sprint(k)] = n
		}
		writeOK(out)

	// Interface values of every kind of concrete type, each reported with its Go
	// type: a top-level []any, then any further top-level values in the stream,
	// each decoded into an any (a top-level interface value).
	case "interface_values":
		dec := gob.NewDecoder(bytes.NewReader(data))
		var elems []any
		if err := dec.Decode(&elems); err != nil {
			writeErr(fmt.Sprintf("decode []any: %v", err))
			return
		}
		for {
			var v any
			err := dec.Decode(&v)
			if err == io.EOF {
				break
			}
			if err != nil {
				writeErr(fmt.Sprintf("decode top-level value %d: %v", len(elems), err))
				return
			}
			elems = append(elems, v)
		}
		out := make([]any, len(elems))
		for i, e := range elems {
			out[i] = map[string]any{"type": fmt.Sprintf("%T", e), "value": tagged(reflect.ValueOf(e))}
		}
		writeOK(out)

	// A top-level []any of structs, reported with each element's Go type, which
	// shows the name the interface value was sent under.
	case "interface_point_slice", "interface_pointer_name", "self_ref_interfaces":
		v, err := decode[[]any](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		out := make([]any, len(v))
		for i, e := range v {
			out[i] = map[string]any{"type": fmt.Sprintf("%T", e), "value": tagged(reflect.ValueOf(e))}
		}
		writeOK(out)

	case "unnamed_marshalers":
		v, err := decode[Stamps](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		byTime := make(map[string]string, len(v.ByTime))
		for k, s := range v.ByTime {
			byTime[k.Format(time.RFC3339Nano)] = s
		}
		writeOK(map[string]any{
			"Ptr":    v.Ptr.Format(time.RFC3339Nano),
			"ByName": map[string]string{"start": v.ByName["start"].Format(time.RFC3339Nano)},
			"ByTime": byTime,
			"Pair":   []string{v.Pair[0].Format(time.RFC3339Nano), v.Pair[1].Format(time.RFC3339Nano)},
			"At":     v.At.Format(time.RFC3339Nano),
			"ID":     v.ID.String(),
		})

	case "unnamed_struct_types":
		v, err := decode[TwoMaps](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		writeOK(tagged(reflect.ValueOf(v)))

	// Reported with tagged, so a nil *[3]int is null and any other array a list.
	// A stream of Box values, each Value reported with its Go type.
	case "interface_wrapped":
		dec := gob.NewDecoder(bytes.NewReader(data))
		var out []any
		for {
			var b Box
			err := dec.Decode(&b)
			if err == io.EOF {
				break
			}
			if err != nil {
				writeErr(fmt.Sprintf("decode value %d: %v", len(out), err))
				return
			}
			out = append(out, typedValue(b.Value))
		}
		writeOK(out)

	// A map[any]int, its keys reported with their Go types: int(1), int64(1).
	case "interface_any_keys":
		v, err := decode[map[any]int](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		out := make(map[string]int, len(v))
		for k, n := range v {
			out[fmt.Sprintf("%T(%v)", k, k)] = n
		}
		writeOK(out)

	// One top-level interface value: Decode(&v) with v any.
	case "interface_toplevel_point":
		var v any
		if err := gob.NewDecoder(bytes.NewReader(data)).Decode(&v); err != nil {
			writeErr(err.Error())
			return
		}
		writeOK(typedValue(v))

	case "self_ref_fields":
		v, err := decode[SelfRef](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		writeOK(tagged(reflect.ValueOf(v)))

	// Three top-level values: an S, an M and an A.
	case "self_ref_toplevel":
		dec := gob.NewDecoder(bytes.NewReader(data))
		var s SelfS
		var m SelfM
		var a SelfA
		for i, v := range []any{&s, &m, &a} {
			if err := dec.Decode(v); err != nil {
				writeErr(fmt.Sprintf("decode value %d: %v", i, err))
				return
			}
		}
		writeOK([]any{tagged(reflect.ValueOf(s)), tagged(reflect.ValueOf(m)), tagged(reflect.ValueOf(a))})

	case "samename_pair":
		v, err := decode[SamePair](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		writeOK(tagged(reflect.ValueOf(v)))

	case "samename_point":
		v, err := decode[SameName](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		writeOK(tagged(reflect.ValueOf(v)))

	case "samename_twins":
		v, err := decode[Twins](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		writeOK(tagged(reflect.ValueOf(v)))

	// Reports whether each map is nil: Go sends an empty map, and omits a nil one.
	case "has_map":
		v, err := decode[HasMap](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		writeOK(map[string]any{"M": v.M, "MNil": v.M == nil, "N": v.N, "NNil": v.N == nil, "X": v.X})

	// A []any, a map[string]any, a map[any]int and a top-level interface, each
	// value reported with its Go type.
	case "interface_nils":
		dec := gob.NewDecoder(bytes.NewReader(data))
		var list []any
		var byName map[string]any
		var byAny map[any]int
		var top any = "not decoded"
		for i, v := range []any{&list, &byName, &byAny, &top} {
			if err := dec.Decode(v); err != nil {
				writeErr(fmt.Sprintf("decode value %d: %v", i, err))
				return
			}
		}
		keys := map[string]int{}
		for k, n := range byAny {
			keys[fmt.Sprintf("%T(%v)", k, k)] = n
		}
		items := make([]any, len(list))
		for i, e := range list {
			items[i] = typedValue(e)
		}
		writeOK([]any{items, map[string]any{"a": typedValue(byName["a"])}, keys, typedValue(top)})

	// A stream of HasBytes, each B reported as a list of numbers.
	case "has_bytes":
		dec := gob.NewDecoder(bytes.NewReader(data))
		var out []any
		for {
			var v HasBytes
			err := dec.Decode(&v)
			if err == io.EOF {
				break
			}
			if err != nil {
				writeErr(fmt.Sprintf("decode value %d: %v", len(out), err))
				return
			}
			b := make([]int, len(v.B))
			for i, x := range v.B {
				b[i] = int(x)
			}
			out = append(out, map[string]any{"B": b, "N": v.N})
		}
		writeOK(out)

	case "point_map":
		v, err := decode[PointMap](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		writeOK(tagged(reflect.ValueOf(v)))

	// A top-level a.Point, then a top-level b.Point.
	case "samename_stream":
		dec := gob.NewDecoder(bytes.NewReader(data))
		var p a.Point
		var q b.Point
		for i, v := range []any{&p, &q} {
			if err := dec.Decode(v); err != nil {
				writeErr(fmt.Sprintf("decode value %d: %v", i, err))
				return
			}
		}
		writeOK([]any{tagged(reflect.ValueOf(p)), tagged(reflect.ValueOf(q))})

	case "array_pointer_nil", "array_pointer_zero":
		v, err := decode[PtrArray](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		writeOK(tagged(reflect.ValueOf(v)))

	case "array_value_zero", "array_field":
		v, err := decode[ValArray](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		writeOK(tagged(reflect.ValueOf(v)))

	case "wrapper":
		v, err := decode[Wrapper](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		writeOK(tagged(reflect.ValueOf(v)))

	// A top-level []any: every element is an interface value, and the first
	// one whose concrete type is new splits the message.
	case "interface_slice":
		v, err := decode[[]any](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		writeOK(tagged(reflect.ValueOf(v)))

	// A Point sent at the top level, then as an interface's concrete value:
	// the second must reuse the type, not define it again.
	case "point_then_interface":
		dec := gob.NewDecoder(bytes.NewReader(data))
		var p Point
		var c Container
		if err := dec.Decode(&p); err != nil {
			writeErr(fmt.Sprintf("decode point: %v", err))
			return
		}
		if err := dec.Decode(&c); err != nil {
			writeErr(fmt.Sprintf("decode container: %v", err))
			return
		}
		writeOK([]any{tagged(reflect.ValueOf(p)), tagged(reflect.ValueOf(c))})

	// --- BinaryMarshaler: time.Time ---
	case "scalar_time":
		v, err := decode[time.Time](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		writeOK(map[string]interface{}{
			"unix": v.Unix(),
			"utc":  v.UTC().Format(time.RFC3339),
		})

	// --- BinaryMarshaler: uuid.UUID ---
	case "scalar_uuid":
		v, err := decode[uuid.UUID](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		writeOK(v.String())

	case "struct_with_uuid":
		v, err := decode[HasUUID](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		writeOK(map[string]string{"ID": v.ID.String()})

	// --- time.Duration field ---
	case "struct_duration":
		v, err := decode[EventDuration](data)
		if err != nil {
			writeErr(err.Error())
			return
		}
		writeOK(map[string]interface{}{
			"Name":    v.Name,
			"Timeout": int64(v.Timeout),
		})

	default:
		writeErr(fmt.Sprintf("unknown test case: %q", testName))
	}
}

// tagged converts a decoded value to JSON-friendly data that keeps dynamic
// types: a struct becomes an object with its fields plus "gob_type", its Go
// type name, except a time.Time, which becomes its RFC 3339 form.
func tagged(v reflect.Value) any {
	switch v.Kind() {
	case reflect.Interface, reflect.Pointer:
		if v.IsNil() {
			return nil
		}
		return tagged(v.Elem())
	case reflect.Struct:
		if t, ok := v.Interface().(time.Time); ok {
			return t.Format(time.RFC3339Nano)
		}
		out := map[string]any{"gob_type": v.Type().Name()}
		for i := 0; i < v.NumField(); i++ {
			out[v.Type().Field(i).Name] = tagged(v.Field(i))
		}
		return out
	case reflect.Slice, reflect.Array:
		out := make([]any, v.Len())
		for i := range out {
			out[i] = tagged(v.Index(i))
		}
		return out
	case reflect.Map:
		out := make(map[string]any, v.Len())
		for _, k := range v.MapKeys() {
			out[fmt.Sprint(k.Interface())] = tagged(v.MapIndex(k))
		}
		return out
	default:
		return v.Interface()
	}
}

func main() {
	// Register concrete types that may appear inside interface{} fields. Go
	// allows one name per type, so the case that checks the name
	// gob.Register(&Point{}) gives, "*main.Point", registers that instead.
	if len(os.Args) > 1 && os.Args[1] == "interface_pointer_name" {
		gob.Register(&Point{})
	} else {
		gob.Register(Point{})
	}
	gob.Register(Leaf{})
	gob.Register(Inner{})
	gob.Register(Mid{})
	gob.Register(Bag{})
	// Go registers the basic types and slices of them itself, but not maps or
	// []any: the interface_values case needs these.
	gob.Register(map[string]int{})
	gob.Register([]any{})
	gob.Register(Celsius(0))
	gob.Register(time.Time{})
	gob.Register(Box{})
	gob.RegisterName("main.S", SelfS{})
	gob.RegisterName("main.M", SelfM{})
	gob.RegisterName("main.A", SelfA{})
	gob.RegisterName("a.Point", a.Point{})
	gob.RegisterName("b.Point", b.Point{})
	gob.RegisterName("a.Twin", a.Twin{})
	gob.RegisterName("b.Twin", b.Twin{})

	if len(os.Args) < 2 {
		fmt.Fprintln(os.Stderr, "usage: go_verify <test_name>")
		os.Exit(1)
	}

	data, err := io.ReadAll(os.Stdin)
	if err != nil {
		writeErr(fmt.Sprintf("read stdin: %v", err))
		return
	}

	run(os.Args[1], data)
}
