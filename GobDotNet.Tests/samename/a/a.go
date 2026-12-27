// Package a declares struct types whose bare names are also package b's, as two
// packages (or two versions of one type) may: gob sends only the bare name, so
// a.Point and b.Point both arrive as "Point".
package a

// Point has b.Point's name and other fields.
type Point struct{ X int }

// Pair has b.Pair's name and field names, in the other order.
type Pair struct{ X, Y int }

// Twin has b.Twin's name and fields: two Go types with one wire definition.
type Twin struct{ X int }
