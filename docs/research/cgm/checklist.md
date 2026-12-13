# CGM specification checklist

Every element of ISO/IEC 8632-1:1999 (Computer Graphics Metafile, functional specification) with Technical Corrigenda 1
(2006) and 2 (2007), versions 1 to 4. Class and id are the element codes of the binary encoding (ISO/IEC 8632-3); the
clear text encoding is ISO/IEC 8632-4. Status: not started, partial or done. A row is done when both encodings read the
element and a test covers it.

## Class 0: delimiter elements

| Element | Class/Id | Binary | Clear text | Test | Status |
| --- | --- | --- | --- | --- | --- |
| no-op (binary encoding only) | 0/0 | | n/a | | not started |
| BEGIN METAFILE | 0/1 | | | | not started |
| END METAFILE | 0/2 | | | | not started |
| BEGIN PICTURE | 0/3 | | | | not started |
| BEGIN PICTURE BODY | 0/4 | | | | not started |
| END PICTURE | 0/5 | | | | not started |
| BEGIN SEGMENT | 0/6 | | | | not started |
| END SEGMENT | 0/7 | | | | not started |
| BEGIN FIGURE | 0/8 | | | | not started |
| END FIGURE | 0/9 | | | | not started |
| BEGIN PROTECTION REGION | 0/13 | | | | not started |
| END PROTECTION REGION | 0/14 | | | | not started |
| BEGIN COMPOUND LINE | 0/15 | | | | not started |
| END COMPOUND LINE | 0/16 | | | | not started |
| BEGIN COMPOUND TEXT PATH | 0/17 | | | | not started |
| END COMPOUND TEXT PATH | 0/18 | | | | not started |
| BEGIN TILE ARRAY | 0/19 | | | | not started |
| END TILE ARRAY | 0/20 | | | | not started |
| BEGIN APPLICATION STRUCTURE | 0/21 | | | | not started |
| BEGIN APPLICATION STRUCTURE BODY | 0/22 | | | | not started |
| END APPLICATION STRUCTURE | 0/23 | | | | not started |

## Class 1: metafile descriptor elements

| Element | Class/Id | Binary | Clear text | Test | Status |
| --- | --- | --- | --- | --- | --- |
| METAFILE VERSION | 1/1 | | | | not started |
| METAFILE DESCRIPTION | 1/2 | | | | not started |
| VDC TYPE | 1/3 | | | | not started |
| INTEGER PRECISION | 1/4 | | | | not started |
| REAL PRECISION | 1/5 | | | | not started |
| INDEX PRECISION | 1/6 | | | | not started |
| COLOUR PRECISION | 1/7 | | | | not started |
| COLOUR INDEX PRECISION | 1/8 | | | | not started |
| MAXIMUM COLOUR INDEX | 1/9 | | | | not started |
| COLOUR VALUE EXTENT | 1/10 | | | | not started |
| METAFILE ELEMENT LIST | 1/11 | | | | not started |
| METAFILE DEFAULTS REPLACEMENT | 1/12 | | | | not started |
| FONT LIST | 1/13 | | | | not started |
| CHARACTER SET LIST | 1/14 | | | | not started |
| CHARACTER CODING ANNOUNCER | 1/15 | | | | not started |
| NAME PRECISION | 1/16 | | | | not started |
| MAXIMUM VDC EXTENT | 1/17 | | | | not started |
| SEGMENT PRIORITY EXTENT | 1/18 | | | | not started |
| COLOUR MODEL | 1/19 | | | | not started |
| COLOUR CALIBRATION | 1/20 | | | | not started |
| FONT PROPERTIES | 1/21 | | | | not started |
| GLYPH MAPPING | 1/22 | | | | not started |
| SYMBOL LIBRARY LIST | 1/23 | | | | not started |
| PICTURE DIRECTORY | 1/24 | | | | not started |

## Class 2: picture descriptor elements

| Element | Class/Id | Binary | Clear text | Test | Status |
| --- | --- | --- | --- | --- | --- |
| SCALING MODE | 2/1 | | | | not started |
| COLOUR SELECTION MODE | 2/2 | | | | not started |
| LINE WIDTH SPECIFICATION MODE | 2/3 | | | | not started |
| MARKER SIZE SPECIFICATION MODE | 2/4 | | | | not started |
| EDGE WIDTH SPECIFICATION MODE | 2/5 | | | | not started |
| VDC EXTENT | 2/6 | | | | not started |
| BACKGROUND COLOUR | 2/7 | | | | not started |
| DEVICE VIEWPORT | 2/8 | | | | not started |
| DEVICE VIEWPORT SPECIFICATION MODE | 2/9 | | | | not started |
| DEVICE VIEWPORT MAPPING | 2/10 | | | | not started |
| LINE REPRESENTATION | 2/11 | | | | not started |
| MARKER REPRESENTATION | 2/12 | | | | not started |
| TEXT REPRESENTATION | 2/13 | | | | not started |
| FILL REPRESENTATION | 2/14 | | | | not started |
| EDGE REPRESENTATION | 2/15 | | | | not started |
| INTERIOR STYLE SPECIFICATION MODE | 2/16 | | | | not started |
| LINE AND EDGE TYPE DEFINITION | 2/17 | | | | not started |
| HATCH STYLE DEFINITION | 2/18 | | | | not started |
| GEOMETRIC PATTERN DEFINITION | 2/19 | | | | not started |
| APPLICATION STRUCTURE DIRECTORY | 2/20 | | | | not started |

## Class 3: control elements

| Element | Class/Id | Binary | Clear text | Test | Status |
| --- | --- | --- | --- | --- | --- |
| VDC INTEGER PRECISION | 3/1 | | | | not started |
| VDC REAL PRECISION | 3/2 | | | | not started |
| AUXILIARY COLOUR | 3/3 | | | | not started |
| TRANSPARENCY | 3/4 | | | | not started |
| CLIP RECTANGLE | 3/5 | | | | not started |
| CLIP INDICATOR | 3/6 | | | | not started |
| LINE CLIPPING MODE | 3/7 | | | | not started |
| MARKER CLIPPING MODE | 3/8 | | | | not started |
| EDGE CLIPPING MODE | 3/9 | | | | not started |
| NEW REGION | 3/10 | | | | not started |
| SAVE PRIMITIVE CONTEXT | 3/11 | | | | not started |
| RESTORE PRIMITIVE CONTEXT | 3/12 | | | | not started |
| PROTECTION REGION INDICATOR | 3/17 | | | | not started |
| GENERALIZED TEXT PATH MODE | 3/18 | | | | not started |
| MITRE LIMIT | 3/19 | | | | not started |
| TRANSPARENT CELL COLOUR | 3/20 | | | | not started |

## Class 4: graphical primitive elements

| Element | Class/Id | Binary | Clear text | Test | Status |
| --- | --- | --- | --- | --- | --- |
| POLYLINE | 4/1 | | | | not started |
| DISJOINT POLYLINE | 4/2 | | | | not started |
| POLYMARKER | 4/3 | | | | not started |
| TEXT | 4/4 | | | | not started |
| RESTRICTED TEXT | 4/5 | | | | not started |
| APPEND TEXT | 4/6 | | | | not started |
| POLYGON | 4/7 | | | | not started |
| POLYGON SET | 4/8 | | | | not started |
| CELL ARRAY | 4/9 | | | | not started |
| GENERALIZED DRAWING PRIMITIVE | 4/10 | | | | not started |
| RECTANGLE | 4/11 | | | | not started |
| CIRCLE | 4/12 | | | | not started |
| CIRCULAR ARC 3 POINT | 4/13 | | | | not started |
| CIRCULAR ARC 3 POINT CLOSE | 4/14 | | | | not started |
| CIRCULAR ARC CENTRE | 4/15 | | | | not started |
| CIRCULAR ARC CENTRE CLOSE | 4/16 | | | | not started |
| ELLIPSE | 4/17 | | | | not started |
| ELLIPTICAL ARC | 4/18 | | | | not started |
| ELLIPTICAL ARC CLOSE | 4/19 | | | | not started |
| CIRCULAR ARC CENTRE REVERSED | 4/20 | | | | not started |
| CONNECTING EDGE | 4/21 | | | | not started |
| HYPERBOLIC ARC | 4/22 | | | | not started |
| PARABOLIC ARC | 4/23 | | | | not started |
| NON-UNIFORM B-SPLINE | 4/24 | | | | not started |
| NON-UNIFORM RATIONAL B-SPLINE | 4/25 | | | | not started |
| POLYBEZIER | 4/26 | | | | not started |
| POLYSYMBOL | 4/27 | | | | not started |
| BITONAL TILE | 4/28 | | | | not started |
| TILE | 4/29 | | | | not started |

## Class 5: attribute elements

| Element | Class/Id | Binary | Clear text | Test | Status |
| --- | --- | --- | --- | --- | --- |
| LINE BUNDLE INDEX | 5/1 | | | | not started |
| LINE TYPE | 5/2 | | | | not started |
| LINE WIDTH | 5/3 | | | | not started |
| LINE COLOUR | 5/4 | | | | not started |
| MARKER BUNDLE INDEX | 5/5 | | | | not started |
| MARKER TYPE | 5/6 | | | | not started |
| MARKER SIZE | 5/7 | | | | not started |
| MARKER COLOUR | 5/8 | | | | not started |
| TEXT BUNDLE INDEX | 5/9 | | | | not started |
| TEXT FONT INDEX | 5/10 | | | | not started |
| TEXT PRECISION | 5/11 | | | | not started |
| CHARACTER EXPANSION FACTOR | 5/12 | | | | not started |
| CHARACTER SPACING | 5/13 | | | | not started |
| TEXT COLOUR | 5/14 | | | | not started |
| CHARACTER HEIGHT | 5/15 | | | | not started |
| CHARACTER ORIENTATION | 5/16 | | | | not started |
| TEXT PATH | 5/17 | | | | not started |
| TEXT ALIGNMENT | 5/18 | | | | not started |
| CHARACTER SET INDEX | 5/19 | | | | not started |
| ALTERNATE CHARACTER SET INDEX | 5/20 | | | | not started |
| FILL BUNDLE INDEX | 5/21 | | | | not started |
| INTERIOR STYLE | 5/22 | | | | not started |
| FILL COLOUR | 5/23 | | | | not started |
| HATCH INDEX | 5/24 | | | | not started |
| PATTERN INDEX | 5/25 | | | | not started |
| EDGE BUNDLE INDEX | 5/26 | | | | not started |
| EDGE TYPE | 5/27 | | | | not started |
| EDGE WIDTH | 5/28 | | | | not started |
| EDGE COLOUR | 5/29 | | | | not started |
| EDGE VISIBILITY | 5/30 | | | | not started |
| FILL REFERENCE POINT | 5/31 | | | | not started |
| PATTERN TABLE | 5/32 | | | | not started |
| PATTERN SIZE | 5/33 | | | | not started |
| COLOUR TABLE | 5/34 | | | | not started |
| ASPECT SOURCE FLAGS | 5/35 | | | | not started |
| PICK IDENTIFIER | 5/36 | | | | not started |
| LINE CAP | 5/37 | | | | not started |
| LINE JOIN | 5/38 | | | | not started |
| LINE TYPE CONTINUATION | 5/39 | | | | not started |
| LINE TYPE INITIAL OFFSET | 5/40 | | | | not started |
| TEXT SCORE TYPE | 5/41 | | | | not started |
| RESTRICTED TEXT TYPE | 5/42 | | | | not started |
| INTERPOLATED INTERIOR | 5/43 | | | | not started |
| EDGE CAP | 5/44 | | | | not started |
| EDGE JOIN | 5/45 | | | | not started |
| EDGE TYPE CONTINUATION | 5/46 | | | | not started |
| EDGE TYPE INITIAL OFFSET | 5/47 | | | | not started |
| SYMBOL LIBRARY INDEX | 5/48 | | | | not started |
| SYMBOL COLOUR | 5/49 | | | | not started |
| SYMBOL SIZE | 5/50 | | | | not started |
| SYMBOL ORIENTATION | 5/51 | | | | not started |

## Class 6: escape element

| Element | Class/Id | Binary | Clear text | Test | Status |
| --- | --- | --- | --- | --- | --- |
| ESCAPE | 6/1 | | | | not started |

## Class 7: external elements

| Element | Class/Id | Binary | Clear text | Test | Status |
| --- | --- | --- | --- | --- | --- |
| MESSAGE | 7/1 | | | | not started |
| APPLICATION DATA | 7/2 | | | | not started |

## Class 8: segment control and segment attribute elements

| Element | Class/Id | Binary | Clear text | Test | Status |
| --- | --- | --- | --- | --- | --- |
| COPY SEGMENT | 8/1 | | | | not started |
| INHERITANCE FILTER | 8/2 | | | | not started |
| CLIP INHERITANCE | 8/3 | | | | not started |
| SEGMENT TRANSFORMATION | 8/4 | | | | not started |
| SEGMENT HIGHLIGHTING | 8/5 | | | | not started |
| SEGMENT DISPLAY PRIORITY | 8/6 | | | | not started |
| SEGMENT PICK PRIORITY | 8/7 | | | | not started |

## Class 9: application structure descriptor elements

| Element | Class/Id | Binary | Clear text | Test | Status |
| --- | --- | --- | --- | --- | --- |
| APPLICATION STRUCTURE ATTRIBUTE | 9/1 | | | | not started |
