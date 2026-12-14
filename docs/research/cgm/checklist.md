# CGM specification checklist

Every element of ISO/IEC 8632-1:1999 (Computer Graphics Metafile, functional specification) with Technical Corrigenda 1
(2006) and 2 (2007), versions 1 to 4. Class and id are the element codes of the binary encoding (ISO/IEC 8632-3); the
clear text encoding is ISO/IEC 8632-4. Status: not started, partial or done. A row is done when both encodings read the
element and a test covers it. "reported": the element is left out and named in a warning. Partial rows are read but
not fully acted on; why is below.

## Why rows are partial

| Elements | Reason |
| --- | --- |
| BEGIN COMPOUND TEXT PATH | Text on a compound path runs right or left only, without its background or score lines. |
| COLOUR CALIBRATION, FONT PROPERTIES, GLYPH MAPPING | Reported: no device calibration, font matching by properties or glyph tables. |
| GENERALIZED DRAWING PRIMITIVE | Reported: what it draws is private to the writer. |
| SYMBOL LIBRARY LIST, SYMBOL LIBRARY INDEX, SYMBOL COLOUR, SYMBOL SIZE, SYMBOL ORIENTATION, POLYSYMBOL | The symbols are in libraries outside the file, so nothing can be drawn; POLYSYMBOL warns. |
| DEVICE VIEWPORT, DEVICE VIEWPORT SPECIFICATION MODE, DEVICE VIEWPORT MAPPING | Reported: there is no device; the VDC extent gives the picture's size. |
| LINE CLIPPING MODE, EDGE CLIPPING MODE | "locus" is approximated by a clip widened by half the line's width. |
| MARKER CLIPPING MODE | "locus then shape" is taken as "shape". |
| GENERALIZED TEXT PATH MODE | Text that runs up or down is not placed along a path. |
| TILE | LZW-coded tiles (compression 8, which WebCGM does not allow) are not decoded. |
| ALTERNATE CHARACTER SET INDEX | The upper half of 8-bit text is read as Latin-1; another set is reported. |
| PICK IDENTIFIER | It names primitives for picking and draws nothing; the value is not kept. |
| ESCAPE | Only WebCGM's are applied: 45 (alpha) and 22 (transparent cell colour, with the drawing fixes of CGM stage D); others are reported. |
| MESSAGE, APPLICATION DATA | Reported: they draw nothing. |
| SEGMENT HIGHLIGHTING | Highlighted segments are drawn normally. |

## Class 0: delimiter elements

| Element | Class/Id | Binary | Clear text | Test | Status |
| --- | --- | --- | --- | --- | --- |
| no-op (binary encoding only) | 0/0 | yes | n/a | CgmStructureTests | done |
| BEGIN METAFILE | 0/1 | yes | yes | CgmTests, CgmStageBTests | done |
| END METAFILE | 0/2 | yes | yes | CgmTests, CgmStageBTests | done |
| BEGIN PICTURE | 0/3 | yes | yes | CgmTests, CgmStageBTests | done |
| BEGIN PICTURE BODY | 0/4 | yes | yes | CgmTests, CgmStageBTests | done |
| END PICTURE | 0/5 | yes | yes | CgmTests, CgmStageBTests | done |
| BEGIN SEGMENT | 0/6 | yes | yes | CgmStageBTests | done |
| END SEGMENT | 0/7 | yes | yes | CgmStageBTests | done |
| BEGIN FIGURE | 0/8 | yes | yes | CgmStageBTests | done |
| END FIGURE | 0/9 | yes | yes | CgmStageBTests | done |
| BEGIN PROTECTION REGION | 0/13 | yes | yes | CgmStageBTests | done |
| END PROTECTION REGION | 0/14 | yes | yes | CgmStageBTests | done |
| BEGIN COMPOUND LINE | 0/15 | yes | yes | CgmStageBTests | done |
| END COMPOUND LINE | 0/16 | yes | yes | CgmStageBTests | done |
| BEGIN COMPOUND TEXT PATH | 0/17 | yes | yes | CgmStageCTests | partial |
| END COMPOUND TEXT PATH | 0/18 | yes | yes | CgmStageCTests | done |
| BEGIN TILE ARRAY | 0/19 | yes | yes | CgmStageCTests | done |
| END TILE ARRAY | 0/20 | yes | yes | CgmStageCTests | done |
| BEGIN APPLICATION STRUCTURE | 0/21 | yes | yes | CgmStructureTests | done |
| BEGIN APPLICATION STRUCTURE BODY | 0/22 | yes | yes | CgmStructureTests | done |
| END APPLICATION STRUCTURE | 0/23 | yes | yes | CgmStructureTests | done |

## Class 1: metafile descriptor elements

| Element | Class/Id | Binary | Clear text | Test | Status |
| --- | --- | --- | --- | --- | --- |
| METAFILE VERSION | 1/1 | yes | yes | CgmTests, CgmStageBTests | done |
| METAFILE DESCRIPTION | 1/2 | yes | yes | CgmTests, CgmStageBTests | done |
| VDC TYPE | 1/3 | yes | yes | CgmTests, CgmStageBTests | done |
| INTEGER PRECISION | 1/4 | yes | yes | CgmTests, CgmStageBTests | done |
| REAL PRECISION | 1/5 | yes | yes | CgmTests, CgmStageBTests | done |
| INDEX PRECISION | 1/6 | yes | yes | CgmTests, CgmStageBTests | done |
| COLOUR PRECISION | 1/7 | yes | yes | CgmTests, CgmStageBTests | done |
| COLOUR INDEX PRECISION | 1/8 | yes | yes | CgmTests, CgmStageBTests | done |
| MAXIMUM COLOUR INDEX | 1/9 | yes | yes | CgmTests, CgmStageBTests | done |
| COLOUR VALUE EXTENT | 1/10 | yes | yes | CgmTests, CgmStageBTests, CgmChecklistTests | done |
| METAFILE ELEMENT LIST | 1/11 | yes | yes | CgmTests, CgmStageBTests, CgmChecklistTests | done |
| METAFILE DEFAULTS REPLACEMENT | 1/12 | yes | yes | CgmTests, CgmStageBTests | done |
| FONT LIST | 1/13 | yes | yes | CgmTests, CgmStageBTests | done |
| CHARACTER SET LIST | 1/14 | yes | yes | CgmTests, CgmStageBTests, CgmChecklistTests | done |
| CHARACTER CODING ANNOUNCER | 1/15 | yes | yes | CgmTests, CgmStageBTests, CgmChecklistTests | done |
| NAME PRECISION | 1/16 | yes | yes | CgmTests, CgmStageBTests, CgmChecklistTests | done |
| MAXIMUM VDC EXTENT | 1/17 | yes | yes | CgmTests, CgmStageBTests, CgmChecklistTests | done |
| SEGMENT PRIORITY EXTENT | 1/18 | yes | yes | CgmStageBTests, CgmChecklistTests | done |
| COLOUR MODEL | 1/19 | yes | yes | CgmTests, CgmStageBTests, CgmChecklistTests | done |
| COLOUR CALIBRATION | 1/20 | reported | reported | CgmStructureTests, CgmChecklistTests | partial |
| FONT PROPERTIES | 1/21 | reported | reported | CgmStructureTests, CgmChecklistTests | partial |
| GLYPH MAPPING | 1/22 | reported | reported | CgmStructureTests, CgmChecklistTests | partial |
| SYMBOL LIBRARY LIST | 1/23 | yes | yes | CgmStructureTests | partial |
| PICTURE DIRECTORY | 1/24 | yes | yes | CgmStructureTests | done |

## Class 2: picture descriptor elements

| Element | Class/Id | Binary | Clear text | Test | Status |
| --- | --- | --- | --- | --- | --- |
| SCALING MODE | 2/1 | yes | yes | CgmTests, CgmStageBTests | done |
| COLOUR SELECTION MODE | 2/2 | yes | yes | CgmTests, CgmStageBTests | done |
| LINE WIDTH SPECIFICATION MODE | 2/3 | yes | yes | CgmTests, CgmStageBTests | done |
| MARKER SIZE SPECIFICATION MODE | 2/4 | yes | yes | CgmTests, CgmStageBTests | done |
| EDGE WIDTH SPECIFICATION MODE | 2/5 | yes | yes | CgmTests, CgmStageBTests | done |
| VDC EXTENT | 2/6 | yes | yes | CgmTests, CgmStageBTests | done |
| BACKGROUND COLOUR | 2/7 | yes | yes | CgmTests, CgmStageBTests | done |
| DEVICE VIEWPORT | 2/8 | yes | yes | CgmTests, CgmStageBTests, CgmChecklistTests | partial |
| DEVICE VIEWPORT SPECIFICATION MODE | 2/9 | yes | yes | CgmTests, CgmStageBTests, CgmChecklistTests | partial |
| DEVICE VIEWPORT MAPPING | 2/10 | yes | yes | CgmTests, CgmStageBTests, CgmChecklistTests | partial |
| LINE REPRESENTATION | 2/11 | yes | yes | CgmTests, CgmStageBTests | done |
| MARKER REPRESENTATION | 2/12 | yes | yes | CgmTests, CgmStageBTests | done |
| TEXT REPRESENTATION | 2/13 | yes | yes | CgmTests, CgmStageBTests | done |
| FILL REPRESENTATION | 2/14 | yes | yes | CgmTests, CgmStageBTests | done |
| EDGE REPRESENTATION | 2/15 | yes | yes | CgmTests, CgmStageBTests | done |
| INTERIOR STYLE SPECIFICATION MODE | 2/16 | yes | yes | CgmStageBTests, CgmChecklistTests | done |
| LINE AND EDGE TYPE DEFINITION | 2/17 | yes | yes | CgmStageBTests | done |
| HATCH STYLE DEFINITION | 2/18 | yes | yes | CgmStageBTests | done |
| GEOMETRIC PATTERN DEFINITION | 2/19 | yes | yes | CgmStageBTests | done |
| APPLICATION STRUCTURE DIRECTORY | 2/20 | yes | yes | CgmStructureTests | done |

## Class 3: control elements

| Element | Class/Id | Binary | Clear text | Test | Status |
| --- | --- | --- | --- | --- | --- |
| VDC INTEGER PRECISION | 3/1 | yes | yes | CgmTests, CgmStageBTests | done |
| VDC REAL PRECISION | 3/2 | yes | yes | CgmTests, CgmStageBTests | done |
| AUXILIARY COLOUR | 3/3 | yes | yes | CgmTests, CgmStageBTests | done |
| TRANSPARENCY | 3/4 | yes | yes | CgmTests, CgmStageBTests | done |
| CLIP RECTANGLE | 3/5 | yes | yes | CgmTests, CgmStageBTests | done |
| CLIP INDICATOR | 3/6 | yes | yes | CgmTests, CgmStageBTests | done |
| LINE CLIPPING MODE | 3/7 | yes | yes | CgmStageBTests | partial |
| MARKER CLIPPING MODE | 3/8 | yes | yes | CgmStageBTests | partial |
| EDGE CLIPPING MODE | 3/9 | yes | yes | CgmStageBTests | partial |
| NEW REGION | 3/10 | yes | yes | CgmStageBTests | done |
| SAVE PRIMITIVE CONTEXT | 3/11 | yes | yes | CgmStageBTests | done |
| RESTORE PRIMITIVE CONTEXT | 3/12 | yes | yes | CgmStageBTests | done |
| PROTECTION REGION INDICATOR | 3/17 | yes | yes | CgmStageBTests | done |
| GENERALIZED TEXT PATH MODE | 3/18 | yes | yes | CgmTests, CgmStageBTests, CgmStageCTests | partial |
| MITRE LIMIT | 3/19 | yes | yes | CgmStageBTests, CgmChecklistTests | done |
| TRANSPARENT CELL COLOUR | 3/20 | yes | yes | CgmTests, CgmStageBTests, CgmStageCTests | done |

## Class 4: graphical primitive elements

| Element | Class/Id | Binary | Clear text | Test | Status |
| --- | --- | --- | --- | --- | --- |
| POLYLINE | 4/1 | yes | yes | CgmTests, CgmStageBTests | done |
| DISJOINT POLYLINE | 4/2 | yes | yes | CgmTests, CgmStageBTests | done |
| POLYMARKER | 4/3 | yes | yes | CgmTests, CgmStageBTests | done |
| TEXT | 4/4 | yes | yes | CgmTests, CgmStageBTests | done |
| RESTRICTED TEXT | 4/5 | yes | yes | CgmTests, CgmStageBTests | done |
| APPEND TEXT | 4/6 | yes | yes | CgmTests, CgmStageBTests | done |
| POLYGON | 4/7 | yes | yes | CgmTests, CgmStageBTests | done |
| POLYGON SET | 4/8 | yes | yes | CgmTests, CgmStageBTests | done |
| CELL ARRAY | 4/9 | yes | yes | CgmStageCTests | done |
| GENERALIZED DRAWING PRIMITIVE | 4/10 | reported | reported | CgmStructureTests | partial |
| RECTANGLE | 4/11 | yes | yes | CgmTests, CgmStageBTests | done |
| CIRCLE | 4/12 | yes | yes | CgmTests, CgmStageBTests | done |
| CIRCULAR ARC 3 POINT | 4/13 | yes | yes | CgmTests, CgmStageBTests | done |
| CIRCULAR ARC 3 POINT CLOSE | 4/14 | yes | yes | CgmTests, CgmStageBTests | done |
| CIRCULAR ARC CENTRE | 4/15 | yes | yes | CgmTests, CgmStageBTests | done |
| CIRCULAR ARC CENTRE CLOSE | 4/16 | yes | yes | CgmTests, CgmStageBTests | done |
| ELLIPSE | 4/17 | yes | yes | CgmTests, CgmStageBTests | done |
| ELLIPTICAL ARC | 4/18 | yes | yes | CgmTests, CgmStageBTests | done |
| ELLIPTICAL ARC CLOSE | 4/19 | yes | yes | CgmTests, CgmStageBTests | done |
| CIRCULAR ARC CENTRE REVERSED | 4/20 | yes | yes | CgmTests, CgmStageBTests | done |
| CONNECTING EDGE | 4/21 | yes | yes | CgmStageBTests | done |
| HYPERBOLIC ARC | 4/22 | yes | yes | CgmStageCTests | done |
| PARABOLIC ARC | 4/23 | yes | yes | CgmStageCTests | done |
| NON-UNIFORM B-SPLINE | 4/24 | yes | yes | CgmStageCTests | done |
| NON-UNIFORM RATIONAL B-SPLINE | 4/25 | yes | yes | CgmStageCTests | done |
| POLYBEZIER | 4/26 | yes | yes | CgmStageCTests | done |
| POLYSYMBOL | 4/27 | yes | yes | CgmStageCTests, CgmChecklistTests | partial |
| BITONAL TILE | 4/28 | yes | yes | CgmStageCTests | done |
| TILE | 4/29 | yes | yes | CgmStageCTests | partial |

## Class 5: attribute elements

| Element | Class/Id | Binary | Clear text | Test | Status |
| --- | --- | --- | --- | --- | --- |
| LINE BUNDLE INDEX | 5/1 | yes | yes | CgmTests, CgmStageBTests | done |
| LINE TYPE | 5/2 | yes | yes | CgmTests, CgmStageBTests | done |
| LINE WIDTH | 5/3 | yes | yes | CgmTests, CgmStageBTests | done |
| LINE COLOUR | 5/4 | yes | yes | CgmTests, CgmStageBTests | done |
| MARKER BUNDLE INDEX | 5/5 | yes | yes | CgmTests, CgmStageBTests | done |
| MARKER TYPE | 5/6 | yes | yes | CgmTests, CgmStageBTests | done |
| MARKER SIZE | 5/7 | yes | yes | CgmTests, CgmStageBTests | done |
| MARKER COLOUR | 5/8 | yes | yes | CgmTests, CgmStageBTests | done |
| TEXT BUNDLE INDEX | 5/9 | yes | yes | CgmTests, CgmStageBTests | done |
| TEXT FONT INDEX | 5/10 | yes | yes | CgmTests, CgmStageBTests | done |
| TEXT PRECISION | 5/11 | yes | yes | CgmTests, CgmStageBTests | done |
| CHARACTER EXPANSION FACTOR | 5/12 | yes | yes | CgmTests, CgmStageBTests | done |
| CHARACTER SPACING | 5/13 | yes | yes | CgmTests, CgmStageBTests | done |
| TEXT COLOUR | 5/14 | yes | yes | CgmTests, CgmStageBTests | done |
| CHARACTER HEIGHT | 5/15 | yes | yes | CgmTests, CgmStageBTests | done |
| CHARACTER ORIENTATION | 5/16 | yes | yes | CgmTests, CgmStageBTests | done |
| TEXT PATH | 5/17 | yes | yes | CgmTests, CgmStageBTests | done |
| TEXT ALIGNMENT | 5/18 | yes | yes | CgmTests, CgmStageBTests | done |
| CHARACTER SET INDEX | 5/19 | yes | yes | CgmTests, CgmStageBTests | done |
| ALTERNATE CHARACTER SET INDEX | 5/20 | yes | yes | CgmTests, CgmStageBTests | partial |
| FILL BUNDLE INDEX | 5/21 | yes | yes | CgmTests, CgmStageBTests | done |
| INTERIOR STYLE | 5/22 | yes | yes | CgmTests, CgmStageBTests | done |
| FILL COLOUR | 5/23 | yes | yes | CgmTests, CgmStageBTests | done |
| HATCH INDEX | 5/24 | yes | yes | CgmTests, CgmStageBTests | done |
| PATTERN INDEX | 5/25 | yes | yes | CgmStageBTests | done |
| EDGE BUNDLE INDEX | 5/26 | yes | yes | CgmTests, CgmStageBTests | done |
| EDGE TYPE | 5/27 | yes | yes | CgmTests, CgmStageBTests | done |
| EDGE WIDTH | 5/28 | yes | yes | CgmTests, CgmStageBTests | done |
| EDGE COLOUR | 5/29 | yes | yes | CgmChecklistTests | done |
| EDGE VISIBILITY | 5/30 | yes | yes | CgmTests, CgmStageBTests | done |
| FILL REFERENCE POINT | 5/31 | yes | yes | CgmStageBTests | done |
| PATTERN TABLE | 5/32 | yes | yes | CgmStageBTests | done |
| PATTERN SIZE | 5/33 | yes | yes | CgmStageBTests | done |
| COLOUR TABLE | 5/34 | yes | yes | CgmTests, CgmStageBTests | done |
| ASPECT SOURCE FLAGS | 5/35 | yes | yes | CgmTests, CgmStageBTests | done |
| PICK IDENTIFIER | 5/36 | yes | yes | CgmTests, CgmStageBTests | partial |
| LINE CAP | 5/37 | yes | yes | CgmStageBTests | done |
| LINE JOIN | 5/38 | yes | yes | CgmStageBTests | done |
| LINE TYPE CONTINUATION | 5/39 | yes | yes | CgmStageBTests, CgmStageCTests | done |
| LINE TYPE INITIAL OFFSET | 5/40 | yes | yes | CgmStageBTests | done |
| TEXT SCORE TYPE | 5/41 | yes | yes | CgmStageBTests | done |
| RESTRICTED TEXT TYPE | 5/42 | yes | yes | CgmTests, CgmStageBTests | done |
| INTERPOLATED INTERIOR | 5/43 | yes | yes | CgmStageBTests | done |
| EDGE CAP | 5/44 | yes | yes | CgmStageBTests | done |
| EDGE JOIN | 5/45 | yes | yes | CgmStageBTests | done |
| EDGE TYPE CONTINUATION | 5/46 | yes | yes | CgmStageBTests | done |
| EDGE TYPE INITIAL OFFSET | 5/47 | yes | yes | CgmStageBTests | done |
| SYMBOL LIBRARY INDEX | 5/48 | yes | yes | CgmStructureTests | partial |
| SYMBOL COLOUR | 5/49 | yes | yes | CgmStructureTests | partial |
| SYMBOL SIZE | 5/50 | yes | yes | CgmStructureTests | partial |
| SYMBOL ORIENTATION | 5/51 | yes | yes | CgmStructureTests | partial |

## Class 6: escape element

| Element | Class/Id | Binary | Clear text | Test | Status |
| --- | --- | --- | --- | --- | --- |
| ESCAPE | 6/1 | yes | yes | CgmStageBTests | partial |

## Class 7: external elements

| Element | Class/Id | Binary | Clear text | Test | Status |
| --- | --- | --- | --- | --- | --- |
| MESSAGE | 7/1 | yes | yes | CgmStageBTests | partial |
| APPLICATION DATA | 7/2 | yes | yes | CgmStageBTests | partial |

## Class 8: segment control and segment attribute elements

| Element | Class/Id | Binary | Clear text | Test | Status |
| --- | --- | --- | --- | --- | --- |
| COPY SEGMENT | 8/1 | yes | yes | CgmStageBTests | done |
| INHERITANCE FILTER | 8/2 | yes | yes | CgmStageBTests | done |
| CLIP INHERITANCE | 8/3 | yes | yes | CgmStageBTests, CgmChecklistTests | done |
| SEGMENT TRANSFORMATION | 8/4 | yes | yes | CgmStageBTests | done |
| SEGMENT HIGHLIGHTING | 8/5 | yes | yes | CgmStructureTests, CgmChecklistTests | partial |
| SEGMENT DISPLAY PRIORITY | 8/6 | yes | yes | CgmStageBTests | done |
| SEGMENT PICK PRIORITY | 8/7 | yes | yes | CgmStructureTests, CgmChecklistTests | done |

## Class 9: application structure descriptor elements

| Element | Class/Id | Binary | Clear text | Test | Status |
| --- | --- | --- | --- | --- | --- |
| APPLICATION STRUCTURE ATTRIBUTE | 9/1 | yes | yes | CgmStructureTests | done |
