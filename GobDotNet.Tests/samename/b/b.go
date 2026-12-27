// Package b declares struct types whose bare names are also package a's.
package b

// Point has a.Point's name and other fields.
type Point struct{ Name string }

// Pair has a.Pair's name and field names, in the other order.
type Pair struct{ Y, X int }

// Twin has a.Twin's name and fields.
type Twin struct{ X int }
